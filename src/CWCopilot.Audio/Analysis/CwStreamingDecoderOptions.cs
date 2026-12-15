namespace CWCopilot.Audio.Analysis;

public sealed record CwStreamingDecoderOptions
{
    public bool EmitOnSilence { get; init; }

    public TimeSpan WindowDuration { get; init; } = TimeSpan.FromSeconds(10);

    public TimeSpan WindowStep { get; init; } = TimeSpan.FromSeconds(5);

    public TimeSpan MinimumTailDuration { get; init; } = TimeSpan.FromSeconds(2);
}
