using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Domain.Transmission;

public interface IStationCwTransmitter : IAsyncDisposable
{
    bool LastReceiveConfirmed { get; }
    bool LastRestoreSucceeded { get; }
    int LastMessagePartCount { get; }
    RadioFrequency? RestoredFrequency { get; }
    RadioMode? RestoredMode { get; }
    Task SendAtAsync(MorseKeyingPlan plan, RadioFrequency frequency, int rfPowerLevel, CancellationToken token);
    Task StopAsync(CancellationToken cancellationToken = default);
}

/// <summary>Выход станции открывается и проверяется до включения PTT.</summary>
public interface ICwAudioOutput
{
    IPreparedCwAudio Prepare(string endpointId, MorseKeyingPlan plan, int toneHz, int levelPercent);
}

public interface IPreparedCwAudio : IDisposable
{
    Task PlayAsync(CancellationToken token);
}
