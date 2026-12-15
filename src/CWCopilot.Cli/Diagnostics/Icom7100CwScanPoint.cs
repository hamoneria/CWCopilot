using CWCopilot.Audio.Analysis;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Cli.Diagnostics;

public sealed record Icom7100CwScanPoint(
    RadioFrequency Frequency,
    CwToneAnalysisResult Analysis);
