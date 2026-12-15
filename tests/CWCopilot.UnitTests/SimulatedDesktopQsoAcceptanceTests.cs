using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class SimulatedDesktopQsoAcceptanceTests
{
    [Fact]
    public async Task CompleteQsoUsesNormalDesktopRobotAndCreatesStructuredLogEntry()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-simulation-acceptance-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        await using SimulatedAgentApiClient agent = new();
        using DesktopOperatingPreferencesStore operatingPreferences = new(
            Path.Combine(directory, "operating.json"));
        using DesktopCwStylePreferencesStore cwStyle = new(
            Path.Combine(directory, "cw-style.json"));
        try
        {
            using MainWindowViewModel viewModel = new(
                agent,
                new SynchronizationContext(),
                confirmCqRobotArm: static _ => true,
                operatingPreferencesStore: operatingPreferences,
                cwStylePreferencesStore: cwStyle);

            await viewModel.InitializeAsync();
            await viewModel.TakeControlAsync();
            viewModel.SelectedRunMode = AgentRunMode.QsoRobot;
            viewModel.SelectedBand = Assert.Single(
                viewModel.AvailableBands,
                static band => band.Name == "20 m");
            viewModel.FrequencyText = "14050000";
            viewModel.TransmitWpmText = "20";
            viewModel.TransmitPowerText = "13";
            viewModel.CqMaximumCallsText = "1";
            viewModel.CqQuietSecondsText = "0";
            viewModel.CqReplySecondsText = "5";
            viewModel.CqCycleSecondsText = "5";
            viewModel.CqSessionSecondsText = "30";
            viewModel.SelectedQsoRobotStrategy = Assert.Single(
                viewModel.AvailableQsoRobotStrategies,
                static strategy => strategy.InitiateCq);
            await agent.StartScenarioAsync(
                SimulationScenarioKind.CompleteQso,
                speed: 10);

            Task robot = viewModel.StartCqRobotAsync();
            bool logged = await WaitUntilAsync(
                async () => (await agent.GetLogbookAsync()).TotalCount == 1,
                TimeSpan.FromSeconds(12));
            Assert.True(
                logged,
                $"Normal Desktop robot did not log the simulated QSO. " +
                $"Status={viewModel.StatusMessage}; phase={viewModel.QsoPhaseText}; " +
                $"robot={viewModel.QsoRobotState}; timeline=" +
                string.Join(" | ", viewModel.Timeline.Take(12)));
            await viewModel.EmergencyStopAsync();
            await robot.WaitAsync(TimeSpan.FromSeconds(5));

            AgentLogbookResponse logbook = await agent.GetLogbookAsync();
            AgentLogbookEntry entry = Assert.Single(logbook.Entries);
            Assert.Equal("XX1TEST", entry.Callsign);
            Assert.Equal("579", entry.RstReceived);
            Assert.Contains(
                viewModel.TrafficMessages,
                static item => item.IsTransmitted);
            AgentStatusResponse status = await agent.GetStatusAsync();
            Assert.False(status.Radio.IsTransmitting);
            Assert.False((await agent.GetQsoRobotArmStatusAsync()).IsArmed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task AiChatUsesNormalDesktopRobotAndOfflineProviderWithoutHardware()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-ai-simulation-acceptance-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        await using SimulatedAgentApiClient agent = new();
        AiProviderSettingsStore aiSettings = new(Path.Combine(directory, "ai.json"));
        await aiSettings.SaveAsync(new AiProviderSettings(
            Enabled: true,
            PreviewEnabled: false,
            ProviderId: "offline-deterministic"));
        using DesktopOperatingPreferencesStore operatingPreferences = new(
            Path.Combine(directory, "operating.json"));
        using DesktopCwStylePreferencesStore cwStyle = new(
            Path.Combine(directory, "cw-style.json"));
        try
        {
            using MainWindowViewModel viewModel = new(
                agent,
                new SynchronizationContext(),
                confirmAiRobotArm: static _ => true,
                aiSettingsStore: aiSettings,
                aiCredentialStore: new MemoryCredentialStore(),
                operatingPreferencesStore: operatingPreferences,
                cwStylePreferencesStore: cwStyle);

            await viewModel.InitializeAsync();
            await viewModel.TakeControlAsync();
            viewModel.SelectedRunMode = AgentRunMode.AiRobot;
            viewModel.SelectedBand = Assert.Single(
                viewModel.AvailableBands,
                static band => band.Name == "20 m");
            viewModel.FrequencyText = "14050000";
            viewModel.TransmitWpmText = "20";
            viewModel.TransmitPowerText = "13";
            viewModel.AiRobotSessionSecondsText = "30";
            viewModel.AiRobotMaximumMessagesText = "2";
            viewModel.AiRobotMaximumCqCallsText = "1";
            viewModel.AiRobotQuietSecondsText = "0";
            viewModel.AiRobotReplySecondsText = "5";
            viewModel.AiRobotCycleSecondsText = "5";

            Task robot = viewModel.StartAiRobotAsync();
            bool receiverReady = await WaitUntilAsync(
                () => Task.FromResult(viewModel.IsAiRobotSessionReady),
                TimeSpan.FromSeconds(5));
            Assert.True(
                receiverReady,
                $"AI robot did not finish starting its receive pipeline. " +
                $"Status={viewModel.StatusMessage}; phase={viewModel.QsoPhaseText}; " +
                $"readiness={viewModel.AiRobotReadinessMessage}");
            await agent.StartScenarioAsync(SimulationScenarioKind.AiChat, speed: 10);
            bool transmitted = await WaitUntilAsync(
                () => Task.FromResult(
                    viewModel.TrafficMessages.Any(static item =>
                        item.IsTransmitted)),
                TimeSpan.FromSeconds(12));
            Assert.True(
                transmitted,
                $"Normal Desktop AI robot did not transmit. " +
                $"Status={viewModel.StatusMessage}; phase={viewModel.QsoPhaseText}; " +
                $"timeline={string.Join(" | ", viewModel.Timeline.Take(12))}");

            await viewModel.EmergencyStopAsync();
            await robot.WaitAsync(TimeSpan.FromSeconds(5));
            AgentStatusResponse status = await agent.GetStatusAsync();
            Assert.False(status.Radio.IsTransmitting);
            Assert.False((await agent.GetQsoRobotArmStatusAsync()).IsArmed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<bool> WaitUntilAsync(
        Func<Task<bool>> condition,
        TimeSpan timeout)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }
            await Task.Delay(20);
        }
        return await condition();
    }

    private sealed class MemoryCredentialStore : IAiCredentialStore
    {
        private readonly Dictionary<string, string> _values =
            new(StringComparer.Ordinal);

        public void Save(string credentialId, string secret) =>
            _values[credentialId] = secret;

        public string? Read(string credentialId) =>
            _values.GetValueOrDefault(credentialId);

        public bool Exists(string credentialId) =>
            _values.ContainsKey(credentialId);

        public void Delete(string credentialId) =>
            _values.Remove(credentialId);
    }
}
