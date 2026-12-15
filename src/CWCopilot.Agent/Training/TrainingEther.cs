using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Training;

public sealed class TrainingEther(TimeProvider clock)
{
    private sealed record Transmission(string Id, TrainingTransmission Audio, float[] Quadrature, long Start, long End);
    private readonly object _sync = new();
    private readonly List<Transmission> _transmissions = [];
    private readonly long _epoch = clock.GetTimestamp();
    private TrainingConditions _conditions = new();
    private long _conditionsStart;
    private TrainingConditions? _previousConditions;
    private long _temporaryConditionsEnd;
    private long _discardedThroughSample;
    private long CurrentSample => (long)(clock.GetElapsedTime(_epoch).TotalSeconds * CwPcmGenerator.SampleRate);

    public TrainingRoomStatus Status
    {
        get
        {
            lock (_sync)
            {
                long now = CurrentSample;
                if (_previousConditions is not null && now >= _temporaryConditionsEnd) RestoreConditions();
                return new("Учебный эфир", CwPcmGenerator.SampleRate, _conditions.NoiseLevel,
                    _transmissions.Count(t => t.End > now), _conditions);
            }
        }
    }

    public void Configure(TrainingConditions conditions)
    {
        ArgumentNullException.ThrowIfNull(conditions);
        if (!double.IsFinite(conditions.NoiseLevel) || conditions.NoiseLevel is < 0 or > 0.5 ||
            !double.IsFinite(conditions.SignalLevel) || conditions.SignalLevel is < 0 or > 1 ||
            !double.IsFinite(conditions.Fading) || conditions.Fading is < 0 or > 1 ||
            !double.IsFinite(conditions.FrequencyDriftHzPerSecond) || Math.Abs(conditions.FrequencyDriftHzPerSecond) > 10 ||
            !double.IsFinite(conditions.ImpulseNoiseLevel) || conditions.ImpulseNoiseLevel is < 0 or > 0.5)
            throw new ArgumentOutOfRangeException(nameof(conditions));
        lock (_sync)
        {
            _conditions = conditions;
            _conditionsStart = CurrentSample;
            _previousConditions = null;
        }
    }

    public void ConfigureTemporary(TrainingConditions conditions, TimeSpan duration)
    {
        lock (_sync)
        {
            TrainingConditions previous = _previousConditions ?? _conditions;
            Configure(conditions);
            _previousConditions = previous;
            _temporaryConditionsEnd = CurrentSample + (long)(duration.TotalSeconds * CwPcmGenerator.SampleRate);
        }
    }

    public void RestoreConditions()
    {
        lock (_sync)
        {
            if (_previousConditions is not null) Configure(_previousConditions);
        }
    }

    public TrainingTransmissionReceipt Transmit(TrainingTransmission audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        if (string.IsNullOrWhiteSpace(audio.StationId) || audio.StationId.Length > 64 ||
            audio.FrequencyHz is < 100_000 or > 1_000_000_000 || audio.Samples is not { Length: > 0 and <= 480_000 } ||
            audio.Samples.Any(s => !float.IsFinite(s) || Math.Abs(s) > 1))
            throw new ArgumentException("Некорректная учебная передача.", nameof(audio));
        lock (_sync)
        {
            long now = CurrentSample;
            foreach (Transmission expired in _transmissions.Where(t => t.End < now - 16_000))
                _discardedThroughSample = Math.Max(_discardedThroughSample, expired.End);
            _transmissions.RemoveAll(t => t.End < now - 16_000);
            if (_transmissions.Count >= 32 || _transmissions.Any(t => t.Audio.StationId == audio.StationId && t.End > CurrentSample))
                throw new InvalidOperationException("Учебный передатчик занят.");
            string id = Guid.NewGuid().ToString("N");
            long start = CurrentSample;
            float[] samples = (float[])audio.Samples.Clone();
            _transmissions.Add(new(id, audio with { Samples = samples }, Quadrature(samples), start, start + samples.Length));
            return new(id, start, audio.Samples.Length);
        }
    }

    public void Stop(string stationId)
    {
        lock (_sync)
        {
            for (int i = 0; i < _transmissions.Count; i++)
                if (_transmissions[i].Audio.StationId == stationId)
                    _transmissions[i] = _transmissions[i] with { End = Math.Min(_transmissions[i].End, CurrentSample) };
        }
    }

    public TrainingAudioBlock Receive(TrainingAudioRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Count is < 80 or > 1600 || request.FrequencyHz is < 100_000 or > 1_000_000_000)
            throw new ArgumentOutOfRangeException(nameof(request));
        lock (_sync)
        {
            long now = CurrentSample;
            if (_previousConditions is not null && now >= _temporaryConditionsEnd) RestoreConditions();
            long start = request.Cursor ?? Math.Max(0, now - request.Count);
            // Задержка планировщика сама по себе не теряет PCM: дочитываем сохранённую очередь.
            // Разрыв означает только действительно удалённые данные либо невозможный курсор.
            bool discontinuity = start < _discardedThroughSample || start < 0 || start > now;
            if (discontinuity) start = Math.Max(0, now - request.Count);
            int count = (int)Math.Clamp(now - start, 0, request.Count);
            float[] samples = new float[count];
            for (int i = 0; i < count; i++)
            {
                long time = start + i;
                long conditionTime = time - _conditionsStart;
                uint hash = unchecked((uint)conditionTime * 747796405u + (uint)_conditions.Seed * 2891336453u);
                hash = ((hash >> (int)((hash >> 28) + 4)) ^ hash) * 277803737u;
                double value = (((hash >> 22) ^ hash) / (double)uint.MaxValue * 2 - 1) * _conditions.NoiseLevel;
                if (hash % 40000 < 24) value += _conditions.ImpulseNoiseLevel * Math.Sin(conditionTime * 0.91);
                foreach (Transmission transmission in _transmissions)
                {
                    if (transmission.Audio.StationId == request.StationId || time < transmission.Start || time >= transmission.End) continue;
                    double detuning = Math.Abs(transmission.Audio.FrequencyHz - request.FrequencyHz);
                    if (detuning > 500) continue;
                    double gain = Math.Exp(-detuning * detuning / (2 * 150d * 150d));
                    double fading = 1 - _conditions.Fading * (0.5 + 0.5 * Math.Sin(conditionTime / 8000d * 1.7));
                    int offset = (int)(time - transmission.Start);
                    double seconds = offset / (double)CwPcmGenerator.SampleRate;
                    double phase = 2 * Math.PI * ((transmission.Audio.FrequencyHz - request.FrequencyHz) * seconds +
                        0.5 * _conditions.FrequencyDriftHzPerSecond * seconds * seconds);
                    double shifted = transmission.Audio.Samples[offset] * Math.Cos(phase) - transmission.Quadrature[offset] * Math.Sin(phase);
                    value += shifted * _conditions.SignalLevel * gain * fading;
                }
                samples[i] = (float)Math.Clamp(value, -1, 1);
            }
            // Очистка выполняется при новой передаче. Быстрый приёмник не удаляет
            // ещё доступный хвост из-под отставшего; память ограничена 32 передачами.
            return new(start + count, samples, discontinuity);
        }
    }

    // Аналитический сигнал позволяет сдвигать тон без изменения скорости ключа.
    private static float[] Quadrature(float[] samples)
    {
        const int radius = 31;
        float[] result = new float[samples.Length];
        for (int tap = -radius; tap <= radius; tap++)
        {
            if ((tap & 1) == 0) continue;
            double coefficient = 2 / (Math.PI * tap) * (0.54 + 0.46 * Math.Cos(Math.PI * tap / radius));
            for (int index = Math.Max(0, tap); index < Math.Min(samples.Length, samples.Length + tap); index++)
                result[index] += (float)(samples[index - tap] * coefficient);
        }
        return result;
    }
}
