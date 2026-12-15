using System.Globalization;
using System.Text;
using CWCopilot.Domain.Qso;
using CWCopilot.Storage.Updates;

namespace CWCopilot.Storage.Adif;

public static class AdifFormatter
{
    public const string AdifVersion = "3.1.7";
    public const string ProgramId = "CWCopilot";

    public static string FormatHeader(DateTimeOffset createdAt, string? programVersion = null)
    {
        string normalizedVersion = ValidateAscii(programVersion ?? ProductBuild.Current.Version, nameof(programVersion));
        StringBuilder builder = new();
        AppendField(builder, "ADIF_VER", AdifVersion);
        AppendField(builder, "CREATED_TIMESTAMP", createdAt.ToUniversalTime().ToString(
            "yyyyMMdd HHmmss",
            CultureInfo.InvariantCulture));
        AppendField(builder, "PROGRAMID", ProgramId);
        AppendField(builder, "PROGRAMVERSION", normalizedVersion);
        return builder.Append("<EOH>").ToString();
    }

    public static string FormatRecord(QsoLogEntry entry, string stationCallsign)
    {
        ArgumentNullException.ThrowIfNull(entry);
        string normalizedStationCallsign = ValidateAscii(stationCallsign, nameof(stationCallsign))
            .Trim()
            .ToUpperInvariant();
        if (normalizedStationCallsign.Length == 0)
        {
            throw new ArgumentException("Station callsign cannot be empty.", nameof(stationCallsign));
        }

        StringBuilder builder = new();
        AppendField(builder, "QSO_DATE", entry.StartedAtUtc.ToString(
            "yyyyMMdd",
            CultureInfo.InvariantCulture));
        AppendField(builder, "TIME_ON", entry.StartedAtUtc.ToString(
            "HHmmss",
            CultureInfo.InvariantCulture));
        AppendField(builder, "CALL", entry.Callsign);
        AppendField(builder, "FREQ", entry.Frequency.Megahertz.ToString(
            "0.######",
            CultureInfo.InvariantCulture));
        AppendField(builder, "MODE", "CW");
        AppendOptionalField(builder, "RST_SENT", entry.RstSent);
        AppendOptionalField(builder, "RST_RCVD", entry.RstReceived);
        AppendField(builder, "STATION_CALLSIGN", normalizedStationCallsign);
        return builder.Append("<EOR>").ToString();
    }

    private static void AppendOptionalField(StringBuilder builder, string name, string? value)
    {
        if (value is not null)
        {
            AppendField(builder, name, value);
        }
    }

    private static void AppendField(StringBuilder builder, string name, string value)
    {
        string asciiValue = ValidateAscii(value, name);
        builder.Append('<')
            .Append(name)
            .Append(':')
            .Append(asciiValue.Length.ToString(CultureInfo.InvariantCulture))
            .Append('>')
            .Append(asciiValue);
    }

    private static string ValidateAscii(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Any(static character => character is < (char)32 or > (char)126))
        {
            throw new ArgumentException("ADI string fields must contain printable ASCII only.", parameterName);
        }

        return value;
    }
}
