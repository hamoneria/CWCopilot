using CWCopilot.Audio.Signal;
using CWCopilot.Contracts;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Agent.Training;

public sealed class TrainingScenarios(TrainingEther ether)
{
    private readonly object _sync = new();
    public static IReadOnlyList<string> Ids { get; } = ["clean", "fading", "two-signals", "drifting-hand", "impulses"];

    public TrainingScenarioReceipt Start(TrainingScenarioRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Ids.Contains(request.ScenarioId) || request.WordsPerMinute is < 8 or > 40 ||
            request.FrequencyHz is < 100_000 or > 1_000_000_000)
            throw new ArgumentException("Выберите учебный сценарий и скорость 8–40 WPM.", nameof(request));
        lock (_sync)
        {
            Stop();
            TrainingConditions conditions = request.ScenarioId switch
            {
                "fading" => new(0.015, 0.35, 0.85, Seed: request.Seed),
                "drifting-hand" => new(0.008, 0.5, 0.3, 2, request.Seed),
                "impulses" => new(0.01, 0.4, Seed: request.Seed, ImpulseNoiseLevel: 0.4),
                _ => new(Seed: request.Seed)
            };
            string[] messages = request.ScenarioId == "two-signals"
                ? ["CQ DE XX0TEST K", "CQ DE XX1TEST K"] : ["CQ DE XX0TEST K"];
            double duration = 0;
            List<TrainingTransmission> transmissions = [];
            for (int index = 0; index < messages.Length; index++)
            {
                MorseKeyingPlan plan = HumanizedCwKeyingPlanner.Create(messages[index], request.WordsPerMinute,
                    request.ScenarioId == "drifting-hand", request.Seed);
                float[] pcm = [.. new float[1600], .. CwPcmGenerator.Generate(plan,
                    messages.Length == 1 ? 700 : index == 0 ? 520 : 940)];
                transmissions.Add(new($"exercise-{index}", request.FrequencyHz, pcm));
                duration = Math.Max(duration, pcm.Length / (double)CwPcmGenerator.SampleRate);
            }
            ether.ConfigureTemporary(conditions, TimeSpan.FromSeconds(duration + 2));
            foreach (TrainingTransmission transmission in transmissions) ether.Transmit(transmission);
            return new(request.ScenarioId, request.Seed, duration, messages);
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            ether.Stop("exercise-0");
            ether.Stop("exercise-1");
            ether.Stop("recording-replay");
            ether.RestoreConditions();
        }
    }
}
