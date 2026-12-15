using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace CWCopilot.Storage.Adif;

/// <summary>Все изменения используют ту же межпроцессную блокировку, что и запись завершённых QSO.</summary>
public sealed class AdifLogbookManager(string filePath, TimeProvider timeProvider, string scopeId = "")
{
    public string ScopeId { get; } = scopeId;
    private static readonly Encoding FileEncoding = new UTF8Encoding(false, true);
    private readonly string _path = Path.GetFullPath(filePath);
    private string BackupDirectory => _path + ".backups";

    public async Task<AdifDocument> ReadAsync(CancellationToken cancellationToken = default) =>
        AdifDocument.Parse(await ReadTextAsync(_path, cancellationToken).ConfigureAwait(false));

    public async Task<AdifLogbookChange> UpdateAsync(string id, IReadOnlyDictionary<string, string> changes,
        CancellationToken cancellationToken = default) =>
        await MutateAsync(document =>
        {
            AdifDocumentRecord existing = document.Records.Find(record => record.Id == id)
                ?? throw new AdifLogbookConflictException();
            foreach ((string field, string value) in changes)
            {
                if (field is not ("CALL" or "QSO_DATE" or "TIME_ON" or "FREQ" or "MODE" or "RST_SENT" or "RST_RCVD" or "COMMENT"))
                    throw new ArgumentException("Это поле журнала нельзя изменить.", nameof(changes));
                if (string.IsNullOrEmpty(value)) existing.Fields.Remove(field);
                else existing.Fields[field] = value;
            }
            existing.Validate();
            if (document.Records.Any(record => !ReferenceEquals(record, existing) && record.SameContact(existing)))
                throw new InvalidDataException("Такая связь уже есть в журнале. Изменения не сохранены.");
            return (1, 0);
        }, cancellationToken).ConfigureAwait(false);

    public async Task<AdifLogbookChange> DeleteAsync(string id, CancellationToken cancellationToken = default) =>
        await MutateAsync(document =>
        {
            int index = document.Records.FindIndex(record => record.Id == id);
            if (index < 0) throw new AdifLogbookConflictException();
            document.Records.RemoveAt(index);
            return (1, 0);
        }, cancellationToken).ConfigureAwait(false);

    public async Task<AdifLogbookChange> ImportAsync(string content, CancellationToken cancellationToken = default)
    {
        // Проверяем весь файл до получения блокировки и до изменения журнала.
        AdifDocument incoming = AdifDocument.Parse(content);
        if (incoming.Records.Count == 0) throw new InvalidDataException("В выбранном файле нет связей для импорта.");
        return await MutateAsync(document =>
        {
            foreach ((string name, string value) in incoming.HeaderFields) document.HeaderFields.TryAdd(name, value);
            Dictionary<string, List<AdifDocumentRecord>> identities = document.Records.GroupBy(static record => record.ContactIdentity)
                .ToDictionary(static group => group.Key, static group => group.ToList(), StringComparer.Ordinal);
            int added = 0;
            foreach (AdifDocumentRecord record in incoming.Records)
            {
                if (!identities.TryGetValue(record.ContactIdentity, out List<AdifDocumentRecord>? existing))
                {
                    existing = [];
                    identities[record.ContactIdentity] = existing;
                }
                if (existing.Any(record.SameContact)) continue;
                document.Records.Add(record);
                existing.Add(record);
                added++;
            }
            return (added, incoming.Records.Count - added);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<AdifLogbookBackup> BackupAsync(CancellationToken cancellationToken = default)
    {
        await using FileStream fileLock = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
        string current = await ReadTextAsync(_path, cancellationToken).ConfigureAwait(false);
        return await SaveBackupAsync(current, cancellationToken).ConfigureAwait(false);
    }

    public IReadOnlyList<AdifLogbookBackup> ListBackups()
    {
        if (!Directory.Exists(BackupDirectory)) return [];
        return Directory.EnumerateFiles(BackupDirectory, "*.adi")
            .Select(static path => new FileInfo(path))
            .Where(static file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out _))
            .OrderByDescending(static file => file.LastWriteTimeUtc)
            .Select(static file => new AdifLogbookBackup(Path.GetFileNameWithoutExtension(file.Name),
                new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero), file.Length)).ToArray();
    }

    public async Task<AdifLogbookChange> RestoreAsync(string backupId, CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParseExact(backupId, "N", out _)) throw new ArgumentException("Некорректная резервная копия.", nameof(backupId));
        await using FileStream fileLock = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
        string backupPath = Path.Combine(BackupDirectory, backupId + ".adi");
        if (!File.Exists(backupPath)) throw new InvalidDataException("Эта резервная копия больше недоступна. Обновите список.");
        string restored = await ReadTextAsync(backupPath, cancellationToken).ConfigureAwait(false);
        AdifDocument document = AdifDocument.Parse(restored);
        string current = await ReadTextAsync(_path, cancellationToken).ConfigureAwait(false);
        AdifLogbookBackup backup = await SaveBackupAsync(current, cancellationToken).ConfigureAwait(false);
        await WriteAtomicallyAsync(_path, restored, cancellationToken).ConfigureAwait(false);
        return new(document.Records.Count, 0, document.Records.Count, backup.Id);
    }

    private async Task<AdifLogbookChange> MutateAsync(Func<AdifDocument, (int Changed, int Skipped)> apply,
        CancellationToken cancellationToken)
    {
        await using FileStream fileLock = await AcquireLockAsync(cancellationToken).ConfigureAwait(false);
        string current = await ReadTextAsync(_path, cancellationToken).ConfigureAwait(false);
        AdifDocument document = AdifDocument.Parse(current);
        (int changed, int skipped) = apply(document);
        if (changed == 0) return new(0, skipped, document.Records.Count, null);
        string updated = document.Format(timeProvider.GetUtcNow());
        if (updated.Length > AdifDocument.MaximumLength) throw new InvalidDataException("После изменения журнал превысит 20 МБ.");
        AdifLogbookBackup backup = await SaveBackupAsync(current, cancellationToken).ConfigureAwait(false);
        await WriteAtomicallyAsync(_path, updated, cancellationToken).ConfigureAwait(false);
        return new(changed, skipped, document.Records.Count, backup.Id);
    }

    private async Task<FileStream> AcquireLockAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(15))
            { await Task.Delay(25, cancellationToken).ConfigureAwait(false); }
        }
    }

    private async Task<AdifLogbookBackup> SaveBackupAsync(string content, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(BackupDirectory);
        string id = Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        string path = Path.Combine(BackupDirectory, id + ".adi");
        await WriteAtomicallyAsync(path, content, cancellationToken).ConfigureAwait(false);
        // Последние 30 копий доступны из UI; экспорт позволяет сохранить любую копию отдельно.
        foreach (AdifLogbookBackup old in ListBackups().Skip(30)) File.Delete(Path.Combine(BackupDirectory, old.Id + ".adi"));
        return new(id, timeProvider.GetUtcNow(), FileEncoding.GetByteCount(content));
    }

    private static async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return AdifFormatter.FormatHeader(DateTimeOffset.UnixEpoch);
        await using FileStream input = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            4096, FileOptions.Asynchronous);
        if (input.Length > AdifDocument.MaximumLength) throw new InvalidDataException("Размер ADIF превышает 20 МБ.");
        using StreamReader reader = new(input, FileEncoding);
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAtomicallyAsync(string path, string content, CancellationToken cancellationToken)
    {
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
        try
        {
            await using (FileStream output = new(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await output.WriteAsync(FileEncoding.GetBytes(content), cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
    }
}

public sealed record AdifLogbookChange(int Changed, int Skipped, int TotalCount, string? BackupId);
public sealed record AdifLogbookBackup(string Id, DateTimeOffset CreatedAtUtc, long SizeBytes);
public sealed class AdifLogbookConflictException() : InvalidOperationException("Запись уже изменена или удалена другим клиентом. Обновите журнал и повторите действие.");
