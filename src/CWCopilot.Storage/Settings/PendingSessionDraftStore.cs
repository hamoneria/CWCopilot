using System.Text.Json;

namespace CWCopilot.Storage.Settings;

public sealed record PendingSessionDraft(string StationProfileId, string OperatorCallsign, string Text, Guid DraftId = default);

/// <summary>Локальная страховочная копия несохранённого текста; никогда не запускает передачу.</summary>
public sealed class PendingSessionDraftStore(string filePath) : IDisposable
{
    private readonly string _path = Path.GetFullPath(filePath);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<PendingSessionDraft?> LoadAsync(string stationProfileId, string operatorCallsign,
        CancellationToken token = default)
    {
        IReadOnlyList<PendingSessionDraft> drafts = await LoadForOwnerAsync(stationProfileId, operatorCallsign, token)
            .ConfigureAwait(false);
        return drafts.Count == 0 ? null : drafts[0];
    }

    public async Task<IReadOnlyList<PendingSessionDraft>> LoadForOwnerAsync(string stationProfileId, string operatorCallsign,
        CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return (await ReadAsync(token).ConfigureAwait(false))
                .Where(item => item.StationProfileId == stationProfileId && item.OperatorCallsign == operatorCallsign)
                .Reverse().ToArray();
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(PendingSessionDraft draft, CancellationToken token = default)
    {
        Validate(draft);
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await using FileStream fileLock = await AcquireWriteLockAsync(token).ConfigureAwait(false);
            List<PendingSessionDraft> drafts = await ReadAsync(token).ConfigureAwait(false);
            drafts.RemoveAll(item => SameDraft(item, draft));
            drafts.Add(draft);
            // Не удаляем старые несохранённые тексты молча при достижении лимита.
            if (drafts.Count > 64) throw new InvalidDataException("Слишком много несохранённых черновиков.");
            await WriteAsync(drafts, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task RemoveAsync(PendingSessionDraft expected, CancellationToken token = default)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await using FileStream fileLock = await AcquireWriteLockAsync(token).ConfigureAwait(false);
            List<PendingSessionDraft> drafts = await ReadAsync(token).ConfigureAwait(false);
            if (drafts.RemoveAll(item => item == expected) > 0)
                await WriteAsync(drafts, token).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private static bool SameDraft(PendingSessionDraft left, PendingSessionDraft right) =>
        left.DraftId == right.DraftId && left.StationProfileId == right.StationProfileId && left.OperatorCallsign == right.OperatorCallsign;

    private async Task<FileStream> AcquireWriteLockAsync(CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return new FileStream(_path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33 && attempt < 100)
            { await Task.Delay(20, token).ConfigureAwait(false); }
        }
    }

    private async Task<List<PendingSessionDraft>> ReadAsync(CancellationToken token)
    {
        if (!File.Exists(_path)) return [];
        await using FileStream stream = new(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 2 * 1024 * 1024) throw new InvalidDataException("Файл черновиков слишком большой.");
        List<PendingSessionDraft> drafts = await JsonSerializer.DeserializeAsync<List<PendingSessionDraft>>(stream,
            cancellationToken: token).ConfigureAwait(false) ?? throw new InvalidDataException("Файл черновиков повреждён.");
        if (drafts.Count > 64) throw new InvalidDataException("Файл черновиков повреждён.");
        foreach (PendingSessionDraft draft in drafts) Validate(draft);
        return drafts;
    }

    private static void Validate(PendingSessionDraft draft)
    {
        if (draft is null || string.IsNullOrWhiteSpace(draft.StationProfileId) || draft.StationProfileId.Length > 128 ||
            draft.OperatorCallsign is null || draft.OperatorCallsign.Length > 64 || draft.Text is null || draft.Text.Length > 4096)
            throw new InvalidDataException("Некорректный черновик.");
    }

    private async Task WriteAsync(List<PendingSessionDraft> drafts, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temp = _path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            await using (FileStream stream = new(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, drafts, cancellationToken: token).ConfigureAwait(false);
                await stream.FlushAsync(token).ConfigureAwait(false);
            }
            File.Move(temp, _path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public void Dispose() => _gate.Dispose();
}
