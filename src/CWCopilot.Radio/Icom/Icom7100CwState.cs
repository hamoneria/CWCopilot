using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Icom;

public sealed record Icom7100CwState(
    RadioFrequency Frequency,
    Icom7100ModeSetting Mode,
    Icom7100BreakInMode BreakInMode,
    int KeySpeedLevel,
    int RfPowerLevel);
