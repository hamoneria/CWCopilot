using CWCopilot.Domain.Radio;

namespace CWCopilot.Radio.Icom;

public sealed record Icom7100ProbeResult(
    RadioFrequency Frequency,
    RadioMode Mode);

