using System.Diagnostics;
using System.Text;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Storage.Adif;

public sealed class AdifLogStore(
    string filePath,
    TimeProvider timeProvider,
    string? programVersion = null) : IDisposable
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private readonly string _filePath = Path.GetFullPath(
        string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("File path cannot be empty.", nameof(filePath))
            : filePath);
    private readonly TimeProvider _timeProvider =
        timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    private readonly string? _programVersion = programVersion;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task AppendAsync(
        QsoLogEntry entry,
        string stationCallsign,
        CancellationToken cancellationToken = default)
    {
        string record = AdifFormatter.FormatRecord(entry, stationCallsign);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Блокировка принадлежит файлу, а не экземпляру хранилища. Она действует и между процессами.
            await using FileStream fileLock = await AcquireFileLockAsync(cancellationToken)
                .ConfigureAwait(false);

            string current = File.Exists(_filePath)
                ? await File.ReadAllTextAsync(_filePath, FileEncoding, cancellationToken)
                    .ConfigureAwait(false)
                : AdifFormatter.FormatHeader(_timeProvider.GetUtcNow(), _programVersion);
            if (!current.Contains("<EOH>", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Existing ADI file has no end-of-header tag.");
            }

            // Повтор подтверждённого запроса после потери сетевого ответа не создаёт второй QSO.
            if (current.Contains(record, StringComparison.Ordinal)) return;
            AdifDocumentRecord candidate = AdifDocument.Parse(record).Records[0];
            if (AdifDocument.Parse(current).Records.Any(existing => existing.SameContact(candidate))) return;

            string updated = current.TrimEnd('\r', '\n') + "\r\n" + record + "\r\n";
            string temporaryPath = _filePath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                await using (FileStream output = new(temporaryPath, FileMode.CreateNew,
                    FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await output.WriteAsync(FileEncoding.GetBytes(updated), cancellationToken).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
                File.Move(temporaryPath, _filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<FileStream> AcquireFileLockAsync(CancellationToken cancellationToken)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(_filePath + ".lock", FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(25, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
