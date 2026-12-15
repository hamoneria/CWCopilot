namespace CWCopilot.Domain.Qso;

public static class CwReport
{
    public static string? Parse(string text)
    {
        string[] words = text.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        int correction = Array.FindLastIndex(words, w => w is "HH" or "EEEEEEEE" or "CORR");
        if (correction >= 0) words = words[(correction + 1)..];
        int marker = Array.IndexOf(words, "RST");
        if (marker >= 0)
        {
            string? first = ReadAt(words, marker + 1);
            for (int i = marker + 2; i < words.Length; i++)
                if (words[i] == "RST" && ReadAt(words, i + 1) != first) return null;
            return first;
        }
        for (int i = 0; i < words.Length; i++)
        {
            if (words[i] is "NAME" or "QTH" or "NR" or "AGE" or "PWR") break;
            if (i == 0 || words[i - 1] is "R" or "UR" or "RR" or "TNX" || CqMessageParser.IsStationCallsign(words[i - 1]))
            {
                string? report = ReadAt(words, i);
                if (report is not null) return report;
            }
        }
        return null;
    }

    private static string? ReadAt(string[] words, int i)
    {
        if (i >= words.Length) return null;
        string report = words[i].Replace('N', '9');
        if (report.Length != 3 || report[0] is < '1' or > '5' ||
            report[1] is < '1' or > '9' || report[2] is < '1' or > '9') return null;
        if (i + 1 < words.Length && words[i + 1].Length == 3 && words[i + 1].All(c => char.IsAsciiDigit(c) || c == 'N') &&
            words[i + 1].Replace('N', '9') != report) return null;
        return report;
    }
}
