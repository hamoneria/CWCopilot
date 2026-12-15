namespace CWCopilot.Domain.Radio;

public static class TransmitBandPolicy
{
    public static string[] Normalize(IEnumerable<string>? bandNames)
    {
        if (bandNames is null)
        {
            return [];
        }

        HashSet<string> requested = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in bandNames)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new ArgumentException(
                    "A TX band name cannot be empty.",
                    nameof(bandNames));
            }

            requested.Add(name.Trim());
        }

        string[] unknown = requested
            .Where(name => !IaruRegion1CwBandCatalog.Bands.Any(
                band => band.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        if (unknown.Length > 0)
        {
            throw new ArgumentException(
                "An unknown TX band was specified.",
                nameof(bandNames));
        }

        return IaruRegion1CwBandCatalog.Bands
            .Where(band => requested.Contains(band.Name))
            .Select(static band => band.Name)
            .ToArray();
    }

    public static bool IsAllowed(IEnumerable<string>? bandNames, RadioFrequency frequency)
    {
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        return band is not null && Normalize(bandNames).Contains(band.Name, StringComparer.Ordinal);
    }

    public static void EnsureAllowed(IEnumerable<string>? bandNames, RadioFrequency frequency)
    {
        if (!IsAllowed(bandNames, frequency))
        {
            throw new InvalidOperationException(
                "TX is blocked by the local antenna profile for the selected band.");
        }
    }
}
