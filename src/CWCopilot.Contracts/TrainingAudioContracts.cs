namespace CWCopilot.Contracts;

// Получатель получает только PCM: текст и эталонные символы через этот контракт не передаются.
public sealed record TrainingTransmission(string StationId, long FrequencyHz, float[] Samples);
public sealed record TrainingTransmissionReceipt(string Id, long StartSample, int SampleCount);
public sealed record TrainingAudioRequest(string StationId, long FrequencyHz, long? Cursor, int Count = 320);
public sealed record TrainingAudioBlock(long NextCursor, float[] Samples, bool Discontinuity = false);
public sealed record TrainingRoomStatus(string Name, int SampleRate, double NoiseLevel, int ActiveTransmissions,
    TrainingConditions? Conditions = null);
public sealed record TrainingConditions(double NoiseLevel = 0.002, double SignalLevel = 0.5, double Fading = 0,
    double FrequencyDriftHzPerSecond = 0, int Seed = 1, double ImpulseNoiseLevel = 0);

public sealed record TrainingScenarioRequest(string ScenarioId, long FrequencyHz = 14_060_000,
    int Seed = 1, int WordsPerMinute = 20);
public sealed record TrainingScenarioReceipt(string ScenarioId, int Seed, double DurationSeconds,
    string[] ExpectedMessages);

public sealed record TrainingHardwareFaults(bool CatDisconnected, bool AudioDisconnected,
    int CatResponseDelayMilliseconds = 0, bool StallCatDuringTransmitStatus = false,
    bool StuckTransmit = false);
