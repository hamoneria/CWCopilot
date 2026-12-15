using System.Globalization;
using System.Resources;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop.Localization;

internal static partial class UiText
{
    private static readonly ResourceManager Resources = new(
        "CWCopilot.Desktop.Resources.Strings",
        typeof(UiText).Assembly);
    private static CultureInfo? _applicationCulture;

    private static CultureInfo EffectiveCulture =>
        Volatile.Read(ref _applicationCulture) ?? CultureInfo.CurrentUICulture;

    public static string Get(string key) =>
        Resources.GetString(key, EffectiveCulture) ??
        Resources.GetString(key, CultureInfo.GetCultureInfo("en")) ??
        key;

    public static string Format(string key, params object?[] arguments) =>
        string.Format(EffectiveCulture, Get(key), arguments);

    public static string DescribeCwSpeed(int wordsPerMinute) =>
        Get(wordsPerMinute switch
        {
            <= 7 => "SpeedFirstSteps",
            <= 10 => "SpeedCalm",
            <= 15 => "SpeedComfortable",
            <= 20 => "SpeedConfident",
            <= 25 => "SpeedExperienced",
            <= 29 => "SpeedHigh",
            _ => "SpeedHighSpeed"
        });

    public static string DescribeCwHumanization(int wordsPerMinute) =>
        Get(wordsPerMinute switch
        {
            <= 7 => "HumanizationNoticeable",
            <= 10 => "HumanizationModerate",
            <= 15 => "HumanizationSmall",
            <= 20 => "HumanizationLight",
            <= 25 => "HumanizationRare",
            _ => "HumanizationSubtle"
        });

    public static bool TryGet(string key, out string value)
    {
        string? resolved = Resources.GetString(key, EffectiveCulture) ??
            Resources.GetString(key, CultureInfo.GetCultureInfo("en"));
        value = resolved ?? string.Empty;
        return resolved is not null;
    }

    public static bool IsRussian =>
        EffectiveCulture.TwoLetterISOLanguageName.Equals(
            "ru",
            StringComparison.OrdinalIgnoreCase);

    // У старых клиентов название роли приходит на языке другого окна.
    // Идентификатор управления и произвольные имена клиентов оставляем без изменений.
    public static string DescribeClientName(string name)
    {
        int separator = name.LastIndexOf(" · ", StringComparison.Ordinal);
        if (separator > 0 && name.Length == separator + 9 && name[(separator + 3)..].All(char.IsAsciiHexDigit))
        {
            string role = name[..separator];
            if (role == "CWCopilot Desktop") return Get("OwnerAtStation") + name[separator..];
            foreach (string key in OwnerRoleKeys)
            {
                if (OwnerCultures.Any(culture => Resources.GetString(key, culture) == role))
                    return Get(key) + name[separator..];
            }
        }
        if (name == Resources.GetString("OwnerAutomation", CultureInfo.GetCultureInfo("ru")))
            return Get("OwnerAutomation");
        return name switch
        {
            "CWCopilot Browser" => Get("OwnerBrowser"),
            "CWCopilot Desktop Settings" => Get("OwnerSettings"),
            "CWCopilot Desktop" => Get("OwnerAtStation"),
            "CWCopilot AI-robot" => Get("OwnerAiRobot"),
            "CWCopilot QSO-robot" => Get("OwnerQsoRobot"),
            _ => name
        };
    }

    private static readonly string[] OwnerRoleKeys = ["OwnerAtStation", "OwnerRemote"];
    private static readonly CultureInfo[] OwnerCultures =
        [CultureInfo.InvariantCulture, CultureInfo.GetCultureInfo("ru"), CultureInfo.GetCultureInfo("de")];

    public static string DescribeAgentEvent(AgentEvent agentEvent)
    {
        ArgumentNullException.ThrowIfNull(agentEvent);
        string? simulationKey = agentEvent.Code switch
        {
            AgentEventCodes.SimulationRxStarted => "EventSimulationRxStarted",
            AgentEventCodes.SimulationRxCompleted => "EventSimulationRxCompleted",
            AgentEventCodes.SimulationRxCancelled => "EventSimulationRxCancelled",
            AgentEventCodes.SimulationRxDecoded => "EventSimulationRxDecoded",
            _ => null
        };
        if (simulationKey is not null)
        {
            return Get(simulationKey);
        }
        if (agentEvent.Type == AgentEventType.QsoLogged)
        {
            return Get("EventQsoLogged");
        }
        if (FailureByCode(agentEvent.Code) is { } known) return known;
        if (agentEvent.Type is AgentEventType.Warning or AgentEventType.Error &&
            KnownFailure(agentEvent.Message) is { } reason) return reason;
        string key = agentEvent.Type switch
        {
            AgentEventType.AgentStarted => "EventAgentStarted",
            AgentEventType.StatusChanged => "EventStatusChanged",
            AgentEventType.OperatorLeaseAcquired => "EventControlAcquired",
            AgentEventType.OperatorLeaseRenewed => "EventControlRenewed",
            AgentEventType.OperatorLeaseReleased => "EventControlReleased",
            AgentEventType.OperatorHandoffRequested => "EventHandoffRequested",
            AgentEventType.OperatorHandoffResolved => "EventHandoffResolved",
            AgentEventType.StopRequested => "EventStopRequested",
            AgentEventType.CwDecoded => "EventCwDecoded",
            AgentEventType.CwReceptionUpdated => "EventReceptionUpdated",
            AgentEventType.QsoRobotArmed => "EventRobotArmed",
            AgentEventType.QsoRobotDisarmed => "EventRobotDisarmed",
            AgentEventType.Warning => "EventWarning",
            AgentEventType.Error => "EventError",
            AgentEventType.CwTransmitStarted => "EventTxStarted",
            AgentEventType.AudioVisualizationUpdated => "EventAudioUpdated",
            AgentEventType.QsoLogged => "EventQsoLogged",
            _ => "EventUnknown"
        };
        return Get(key);
    }

    public static void ApplyLanguage(string language)
    {
        DesktopLanguageSettings.Validate(new(language));
        CultureInfo culture = language == "system"
            ? CultureInfo.InstalledUICulture
            : CultureInfo.GetCultureInfo(language);
        Volatile.Write(ref _applicationCulture, culture);
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentCulture = culture;
    }

    internal static void UseCurrentCultureForTests() =>
        Volatile.Write(ref _applicationCulture, null);
}
