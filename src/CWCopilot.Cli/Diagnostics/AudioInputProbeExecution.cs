using CWCopilot.Audio.Analysis;
using CWCopilot.Audio.Diagnostics;

namespace CWCopilot.Cli.Diagnostics;

public sealed record AudioInputProbeExecution(
    bool Success,
    string LogPath,
    string? WaveFilePath,
    WasapiInputProbeResult? Result,
    CwToneAnalysisResult? ToneAnalysis,
    string? Error,
    CwAudioDecodeResult? DecodeResult = null);
