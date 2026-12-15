using CWCopilot.Contracts;

namespace CWCopilot.SimulatorHost;

public sealed record VirtualAgentPersistentState(
    AgentOperatorProfile Operator,
    AgentHardwareSettings Hardware,
    long FrequencyHz,
    AgentRadioMode Mode,
    IReadOnlyList<AgentLogbookEntry> Logbook);
