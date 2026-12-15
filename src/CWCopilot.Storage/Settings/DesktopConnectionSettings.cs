namespace CWCopilot.Storage.Settings;

public sealed record DesktopConnectionSettings(
    DesktopConnectionMode Mode = DesktopConnectionMode.Local,
    string AgentUrl = "http://127.0.0.1:7310",
    bool RustDeskCompatibilityRelay = false,
    string? CredentialId = null,
    bool TrustedNetworkMode = false,
    string StationProfileId = "default",
    string StationProfileName = "Primary node",
    IReadOnlyList<DesktopStationProfile>? StationProfiles = null,
    bool RequiresAgentReconfiguration = false)
{
    public const string DefaultLocalAgentUrl = "http://127.0.0.1:7310";
    public const string DefaultLocalSimulatorUrl = "http://127.0.0.1:7330";
    public const string LegacyLocalSimulatorUrl = "http://127.0.0.1:7320";
}

public sealed record DesktopStationProfile(
    string Id,
    string Name,
    DesktopConnectionMode Mode = DesktopConnectionMode.Local,
    string AgentUrl = "http://127.0.0.1:7310",
    bool RustDeskCompatibilityRelay = false,
    string? CredentialId = null,
    bool TrustedNetworkMode = false,
    bool RequiresAgentReconfiguration = false);
