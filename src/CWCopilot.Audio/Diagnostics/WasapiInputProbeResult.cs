using CWCopilot.Audio.Signal;

namespace CWCopilot.Audio.Diagnostics;

public sealed record WasapiInputProbeResult(
    int SampleRate,
    int Channels,
    int BitsPerSample,
    AudioSampleEncoding Encoding,
    TimeSpan CapturedDuration,
    long BytesRecorded,
    AudioSignalSnapshot Signal);

