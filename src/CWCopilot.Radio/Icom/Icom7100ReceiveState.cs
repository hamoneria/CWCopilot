using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Icom;

public sealed record Icom7100ReceiveState(
    RadioFrequency Frequency,
    Icom7100ModeSetting Mode,
    int SquelchLevel);
