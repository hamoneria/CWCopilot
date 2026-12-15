namespace CWCopilot.Audio.Diagnostics;

public sealed record WasapiSampleBlock(
    int SampleRate,
    int Channels,
    float[] Samples,
    bool Discontinuity = false,
    long? BufferGeneration = null)
{
    public TimeSpan Duration => TimeSpan.FromSeconds(
        Samples.Length / (double)(SampleRate * Channels));
}
