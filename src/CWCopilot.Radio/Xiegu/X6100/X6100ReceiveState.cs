using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Xiegu.X6100;

public sealed record X6100ReceiveState(
    RadioFrequency Frequency,
    RadioMode Mode,
    byte ModeCode,
    byte Filter,
    int SquelchLevel);
