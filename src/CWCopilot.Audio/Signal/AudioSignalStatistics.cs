namespace CWCopilot.Audio.Signal;

public sealed class AudioSignalStatistics
{
    private const float ClippingThreshold = 0.999f;
    private readonly object _syncRoot = new();
    private long _sampleCount;
    private long _clippedSampleCount;
    private double _sumOfSquares;
    private float _peak;

    public void Add(ReadOnlySpan<float> samples)
    {
        lock (_syncRoot)
        {
            foreach (float sample in samples)
            {
                if (!float.IsFinite(sample))
                {
                    continue;
                }

                float absolute = Math.Abs(sample);
                _peak = Math.Max(_peak, absolute);
                _sumOfSquares += sample * (double)sample;
                _sampleCount++;
                if (absolute >= ClippingThreshold)
                {
                    _clippedSampleCount++;
                }
            }
        }
    }

    public AudioSignalSnapshot GetSnapshot()
    {
        lock (_syncRoot)
        {
            double rms = _sampleCount == 0 ? 0 : Math.Sqrt(_sumOfSquares / _sampleCount);
            return new AudioSignalSnapshot(_sampleCount, _peak, rms, _clippedSampleCount);
        }
    }
}

