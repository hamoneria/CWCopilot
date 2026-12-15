using System.Text;

namespace CWCopilot.Storage.Adif;

public sealed class AdifLogReader(string filePath)
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(false, true);
    private readonly string _filePath = Path.GetFullPath(
        string.IsNullOrWhiteSpace(filePath)
            ? throw new ArgumentException("File path cannot be empty.", nameof(filePath))
            : filePath);

    public async Task<IReadOnlyList<AdifLogRecord>> ReadAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_filePath)) return [];
        // Открытый просмотр не мешает атомарной замене журнала; читатель получает целый снимок.
        await using FileStream input = new(_filePath, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
        if (input.Length > AdifDocument.MaximumLength)
            throw new InvalidDataException("Размер ADIF превышает 20 МБ.");
        using StreamReader reader = new(input, FileEncoding);
        string content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        return AdifDocument.Parse(content).Records.Select(static record => new AdifLogRecord(
            record.StartedAtUtc, record.Callsign, record.FrequencyMegahertz,
            NullIfEmpty(record.Get("MODE")), NullIfEmpty(record.Get("RST_SENT")), NullIfEmpty(record.Get("RST_RCVD")))).ToArray();
    }

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}
