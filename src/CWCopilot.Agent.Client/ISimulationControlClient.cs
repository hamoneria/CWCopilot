using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public interface ISimulationControlClient
{
    Task<SimulationControlState> GetStateAsync(
        CancellationToken cancellationToken = default);

    Task<AgentEvent> InjectAsync(
        SimulationInjectRequest request,
        CancellationToken cancellationToken = default);

    Task<AgentEvent> StartScenarioAsync(
        SimulationStartRequest request,
        CancellationToken cancellationToken = default);

    Task<SimulationControlState> PauseAsync(
        CancellationToken cancellationToken = default);

    Task<SimulationControlState> ResumeAsync(
        CancellationToken cancellationToken = default);

    Task<AgentEvent> StepAsync(
        CancellationToken cancellationToken = default);

    Task<SimulationControlState> StopAsync(
        CancellationToken cancellationToken = default);

    Task<SimulationControlState> ResetAsync(
        CancellationToken cancellationToken = default);

    Task<SimulationControlState> SetTimeScaleAsync(
        double timeScale,
        CancellationToken cancellationToken = default);
}

public sealed record SimulationInjectRequest(
    string Text,
    double WordsPerMinute = 18,
    double ToneFrequencyHz = 700);

public sealed record SimulationStartRequest(
    SimulationScenarioKind Scenario,
    string CorrespondentCallsign = "XX1TEST",
    double WordsPerMinute = 18,
    bool AutomaticReplies = true);

public sealed record SimulationControlState(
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
