using System.Text.Json;
using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed partial class StationSessionTests
{
    [Fact]
    public async Task ImportedAutomationSettingsOpenInManualModeWithoutStartingOrSending()
    {
        string productRoot = Path.Combine(Path.GetTempPath(), "cw-profile-import-server-" + Guid.NewGuid().ToString("N"));
        try
        {
            string sourceRoot = Path.Combine(productRoot, "source");
            string targetRoot = Path.Combine(productRoot, "target");
            LaunchProfile profile = new() { Name = "Synthetic training profile", Training = true, HostsTrainingRoom = true };
            string settings = Path.Combine(sourceRoot, "training", profile.Id, "settings");
            await new OperatorProfileStore(Path.Combine(settings, "operator.json")).SaveAsync(new("XX0TEST"));
            Directory.CreateDirectory(Path.Combine(settings, "imported-automation"));
            StationAutomationSettings expected = new(14_060_000, WordsPerMinute: 24, MaximumAiMessages: 10,
                MaximumTotalTransmissions: 2, InitiateCq: true, ListenBeforeTransmitSeconds: 0);
            await File.WriteAllTextAsync(Path.Combine(settings, "imported-automation", "default.json"), JsonSerializer.Serialize(expected));
            ProfileBackupService exporter = new(sourceRoot, StationSessionStore.ValidateAutomation);
            ProfileBackupArchive archive = await exporter.CaptureAsync(profile);
            ProfileBackupService importer = new(targetRoot, StationSessionStore.ValidateAutomation);
            LaunchProfile imported = await importer.ImportAsync(archive, new(Path.Combine(targetRoot, "settings")), 0, 17431);
            string stationRoot = Path.Combine(targetRoot, "training", imported.Id);
            await using (Station station = await Station.StartAsync(stationRoot))
            {
                StationSessionSnapshot snapshot = await station.Client.GetStationSessionAsync();
                Assert.Equal(AgentRunMode.Manual, snapshot.Mode);
                Assert.Equal(StationSessionRunState.Idle, snapshot.RunState);
                Assert.Equal(expected, snapshot.Automation);
                Assert.Empty(snapshot.History);
                Assert.Equal(0, snapshot.AutomaticTransmitAttempts);
                Assert.Null(snapshot.TransmitStartedAtUtc);
                Assert.False(station.App.Services.GetRequiredService<StationSessionService>().AutomationActive);
                Assert.Null((await station.Client.GetStatusAsync()).OperatorLease);
            }
            await using (Station restarted = await Station.StartAsync(stationRoot))
            {
                StationSessionSnapshot snapshot = await restarted.Client.GetStationSessionAsync();
                Assert.Equal(AgentRunMode.Manual, snapshot.Mode);
                Assert.Equal(expected, snapshot.Automation);
                Assert.Empty(snapshot.History);
                Assert.Equal(0, snapshot.AutomaticTransmitAttempts);
            }
        }
        finally { if (Directory.Exists(productRoot)) Directory.Delete(productRoot, true); }
    }
}
