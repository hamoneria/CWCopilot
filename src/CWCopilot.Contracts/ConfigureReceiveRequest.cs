namespace CWCopilot.Contracts;

public sealed record ConfigureReceiveRequest(
    long FrequencyHz,
    AgentRadioMode Mode,
    byte Filter = 1,
    int SquelchLevel = 0);
