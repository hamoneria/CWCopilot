namespace CWCopilot.Audio.Discovery;

public static class RadioAudioInputSelector
{
    private static readonly string[] SupportedDeviceMarkers =
    [
        "USB Audio CODEC",
        "IC-7100",
        "X6100"
    ];

    public static AudioDeviceInfo? Select(
        IReadOnlyList<AudioDeviceInfo> devices,
        string? savedDeviceId = null,
        string? savedDisplayName = null,
        int? savedOneBasedIndex = null)
    {
        ArgumentNullException.ThrowIfNull(devices);
        AudioDeviceInfo[] inputs = devices
            .Where(static device => device.Flow == AudioDeviceFlow.Input)
            .ToArray();
        AudioDeviceInfo? selected = string.IsNullOrWhiteSpace(savedDeviceId)
            ? null
            : inputs.FirstOrDefault(device =>
                device.Id.Equals(savedDeviceId, StringComparison.Ordinal));
        if (selected is not null)
        {
            return selected;
        }

        if (!string.IsNullOrWhiteSpace(savedDisplayName))
        {
            AudioDeviceInfo[] sameName = inputs.Where(device =>
                device.DisplayName.Equals(savedDisplayName, StringComparison.OrdinalIgnoreCase)).ToArray();
            return sameName.Length == 1 ? sameName[0] : null;
        }

        if (!string.IsNullOrWhiteSpace(savedDeviceId))
        {
            return null;
        }
        if (selected is null && savedOneBasedIndex is int index &&
            index >= 1 && index <= inputs.Length)
        {
            selected = inputs[index - 1];
        }

        if (selected is not null)
        {
            return selected;
        }

        AudioDeviceInfo[] supportedRadioInputs = inputs
            .Where(static device => SupportedDeviceMarkers.Any(marker =>
                device.DisplayName.Contains(marker, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        return supportedRadioInputs.Length == 1 ? supportedRadioInputs[0] : null;
    }
}
