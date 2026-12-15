namespace CWCopilot.Audio.Analysis;

public sealed record CwAudioDecodeCandidate(
    TimeSpan StartOffset,
    TimeSpan Duration,
    CwAudioDecodeResult Result);
