namespace CWCopilot.Agent.Client;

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
