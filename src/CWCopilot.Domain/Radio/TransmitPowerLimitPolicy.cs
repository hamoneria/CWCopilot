namespace CWCopilot.Domain.Radio;

public static class TransmitPowerLimitPolicy
{
    public const int FullScaleRfPowerLevel = 255;

    public const int DefaultMaximumRfPowerLevel = 25;

    public static IReadOnlyDictionary<string, int> Normalize(
        IEnumerable<string>? allowedBandNames,
        IReadOnlyDictionary<string, int>? configuredLimits)
    {
        string[] allowed = TransmitBandPolicy.Normalize(allowedBandNames);
        Dictionary<string, int> source = configuredLimits is null
            ? new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, int>(configuredLimits, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> normalized = new(StringComparer.OrdinalIgnoreCase);
        foreach (string bandName in allowed)
        {
            int limit = source.TryGetValue(bandName, out int configured)
                ? configured
                : DefaultMaximumRfPowerLevel;
            if (limit is < 0 or > FullScaleRfPowerLevel)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(configuredLimits),
                    $"Maximum RF power for band {bandName} must be between 0 and 255.");
            }

            normalized[bandName] = limit;
        }

        return normalized;
    }

    public static int GetMaximum(
        IEnumerable<string>? allowedBandNames,
        IReadOnlyDictionary<string, int>? configuredLimits,
        RadioFrequency frequency)
    {
        TransmitBandPolicy.EnsureAllowed(allowedBandNames, frequency);
        CwBandRecommendation band = IaruRegion1CwBandCatalog.Find(frequency) ??
            throw new InvalidOperationException(
                "No amateur radio band contains the requested frequency.");
        IReadOnlyDictionary<string, int> normalized = Normalize(
            allowedBandNames,
            configuredLimits);
        return normalized[band.Name];
    }

    public static void EnsureWithinLimit(
        IEnumerable<string>? allowedBandNames,
        IReadOnlyDictionary<string, int>? configuredLimits,
        RadioFrequency frequency,
        int requestedRfPowerLevel)
    {
        int maximum = GetMaximum(allowedBandNames, configuredLimits, frequency);
        if (requestedRfPowerLevel is < 0 or > FullScaleRfPowerLevel ||
            requestedRfPowerLevel > maximum)
        {
            throw new InvalidOperationException(
                $"Requested power {requestedRfPowerLevel}/255 exceeds " +
                $"the station profile limit of {maximum}/255.");
        }
    }
}
