namespace CWCopilot.Audio.Discovery;

public sealed record AudioDeviceInfo
{
    public AudioDeviceInfo(
        string id,
        string displayName,
        AudioDeviceFlow flow,
        bool isDefault)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        Id = id;
        DisplayName = displayName;
        Flow = flow;
        IsDefault = isDefault;
    }

    public string Id { get; }

    public string DisplayName { get; }

    public AudioDeviceFlow Flow { get; }

    public bool IsDefault { get; }
}

