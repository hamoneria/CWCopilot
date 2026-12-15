using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Icom;

public sealed record Icom7100ModeSetting(
    RadioMode Mode,
    byte ModeCode,
    byte Filter);
