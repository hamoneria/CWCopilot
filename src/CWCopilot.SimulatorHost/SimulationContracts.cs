using CWCopilot.Contracts;

namespace CWCopilot.SimulatorHost;

public enum SimulationScenarioKind
{
    Manual,
    ReplyToSecondCq,
    NoReply,
    ForeignCq,
    CompleteQso,
    PartialDecode,
    MultipleCallers,
    Timeout,
    AgentError,
    AiChat
}

public sealed record SimulationCwRequest(
    string Text,
    double WordsPerMinute = 18,
    double ToneFrequencyHz = 700);

public sealed record SimulationScenarioRequest(
    SimulationScenarioKind Scenario,
    string CorrespondentCallsign = "XX1TEST",
    double WordsPerMinute = 18,
    bool AutomaticReplies = true);

public sealed record SimulationTimingRequest(double TimeScale);

public sealed record SimulationStateResponse(
    string Mode,
    bool HardwareAccessPossible,
    double TimeScale,
    SimulationScenarioKind Scenario,
    string CorrespondentCallsign,
    bool AutomaticReplies,
    bool IsPaused,
    int ScenarioStep,
    AgentStatusResponse Agent,
    bool VirtualRxActive = false,
    double VirtualRxProgress = 0,
    double? VirtualRxDurationSeconds = null);
