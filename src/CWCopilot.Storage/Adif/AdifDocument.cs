using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CWCopilot.Storage.Adif;

/// <summary>Разбор ADIF по длинам полей: неизвестные поля сохраняются при редактировании.</summary>
public sealed class AdifDocument
{
    public const int MaximumLength = 20 * 1024 * 1024;
    public List<AdifDocumentRecord> Records { get; } = [];
    public Dictionary<string, string> HeaderFields { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static AdifDocument Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Length > MaximumLength) throw new InvalidDataException("Размер ADIF превышает 20 МБ.");
        AdifDocument document = new();
        Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);
        bool headerSeen = false;
        bool recordSeen = false;
        int position = 0;
        while (position < content.Length)
        {
            int open = content.IndexOf('<', position);
            if (open < 0) break;
            int close = content.IndexOf('>', open);
            if (close < 0) throw new InvalidDataException("В ADIF не закрыто описание поля.");
            string[] descriptor = content[(open + 1)..close].Split(':');
            string name = descriptor[0].Trim().ToUpperInvariant();
            position = close + 1;
            if (name == "EOH")
            {
                if (headerSeen || recordSeen) throw new InvalidDataException("Заголовок ADIF находится внутри журнала.");
                foreach ((string fieldName, string value) in fields) document.HeaderFields[fieldName] = value;
                fields.Clear();
                headerSeen = true;
                continue;
            }
            if (name == "EOR")
            {
                AdifDocumentRecord record = new(fields);
                record.Validate();
                document.Records.Add(record);
                fields = new(StringComparer.OrdinalIgnoreCase);
                recordSeen = true;
                continue;
            }
            if (name.Length == 0 || name.Any(static c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
                descriptor.Length < 2 || !int.TryParse(descriptor[1], NumberStyles.None,
                    CultureInfo.InvariantCulture, out int length) || length < 0 || length > content.Length - position)
                throw new InvalidDataException("В ADIF указана неверная длина или имя поля.");
            if (!fields.TryAdd(name, content.Substring(position, length)))
                throw new InvalidDataException("В записи ADIF повторяется одно поле.");
            position += length;
        }
        if (fields.Count > 0) throw new InvalidDataException("Последняя запись ADIF не завершена тегом EOR.");
        if (!headerSeen && !recordSeen && !string.IsNullOrWhiteSpace(content))
            throw new InvalidDataException("Файл не содержит записей ADIF.");
        return document;
    }

    public string Format(DateTimeOffset now)
    {
        string header = AdifFormatter.FormatHeader(now);
        StringBuilder text = new(header[..^5]);
        foreach ((string name, string value) in HeaderFields.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            if (name is "ADIF_VER" or "CREATED_TIMESTAMP" or "PROGRAMID" or "PROGRAMVERSION") continue;
            text.Append('<').Append(name).Append(':').Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append('>').Append(value);
        }
        text.Append("<EOH>\r\n");
        foreach (AdifDocumentRecord record in Records) text.Append(record.Format()).Append("\r\n");
        return text.ToString();
    }
}

public sealed class AdifDocumentRecord(IReadOnlyDictionary<string, string> fields)
{
    public Dictionary<string, string> Fields { get; } = new(fields, StringComparer.OrdinalIgnoreCase);
    public string Id => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Format())));
    public DateTimeOffset StartedAtUtc => DateTimeOffset.ParseExact(
        Get("QSO_DATE") + Get("TIME_ON").PadRight(6, '0'), "yyyyMMddHHmmss",
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    public string Callsign => Get("CALL");
    public decimal? FrequencyMegahertz => decimal.TryParse(Get("FREQ"), NumberStyles.AllowDecimalPoint,
        CultureInfo.InvariantCulture, out decimal frequency) ? frequency : null;
    public string ContactIdentity => string.Join('|', StartedAtUtc.ToString("O", CultureInfo.InvariantCulture),
        Callsign.ToUpperInvariant(), FrequencyMegahertz?.ToString("G29", CultureInfo.InvariantCulture),
        Get("MODE").ToUpperInvariant());
    public string Identity => ContactIdentity + "|" + Get("STATION_CALLSIGN").ToUpperInvariant();
    public bool SameContact(AdifDocumentRecord other) => ContactIdentity == other.ContactIdentity &&
        (Get("STATION_CALLSIGN").Length == 0 || other.Get("STATION_CALLSIGN").Length == 0 ||
         Get("STATION_CALLSIGN").Equals(other.Get("STATION_CALLSIGN"), StringComparison.OrdinalIgnoreCase));

    public string Get(string name) => Fields.GetValueOrDefault(name, string.Empty);

    public void Validate()
    {
        string call = Callsign;
        if (call.Length is < 1 or > 32 || call.Any(static c => !char.IsAsciiLetterOrDigit(c) && c != '/'))
            throw new InvalidDataException("В записи ADIF отсутствует корректный позывной.");
        if (!DateTimeOffset.TryParseExact(Get("QSO_DATE") + Get("TIME_ON").PadRight(6, '0'),
                "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out _))
            throw new InvalidDataException("В записи ADIF указаны неверные дата или время UTC.");
        if (Fields.ContainsKey("FREQ") && FrequencyMegahertz is not > 0)
            throw new InvalidDataException("Частота в ADIF должна быть положительным числом в МГц.");
        if (Get("MODE").Length > 32 || Get("RST_SENT").Length > 16 || Get("RST_RCVD").Length > 16)
            throw new InvalidDataException("Поля режима или рапорта в ADIF слишком длинные.");
    }

    public string Format()
    {
        StringBuilder text = new();
        foreach ((string name, string value) in Fields.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
            text.Append('<').Append(name.ToUpperInvariant()).Append(':')
                .Append(value.Length.ToString(CultureInfo.InvariantCulture)).Append('>').Append(value);
        return text.Append("<EOR>").ToString();
    }
}
