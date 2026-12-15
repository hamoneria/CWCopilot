namespace CWCopilot.Contracts;

// Звук подписывается отдельным потоком. Обычный монитор состояния не получает PCM.
public sealed record AgentAudioPcmFrame(long Sequence, DateTimeOffset TimestampUtc,
    int SampleRate, int Channels, byte[] Pcm16, bool Discontinuity = false);
