using CWCopilot.Contracts;

namespace CWCopilot.Web;

public sealed record WebReceiveRequest(
    long FrequencyHz,
    AgentRadioMode Mode,
    int SquelchLevel);
