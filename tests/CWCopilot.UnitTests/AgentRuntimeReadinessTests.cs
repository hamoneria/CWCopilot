using CWCopilot.Agent;
using CWCopilot.Audio.Discovery;
using CWCopilot.Contracts;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.UnitTests;

public sealed class AgentRuntimeReadinessTests
{
    [Fact]
    public async Task UnconfirmedTransmitIsVisibleAfterRestartBeforeAnyHardwareAccess()
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-recovery-" + Guid.NewGuid().ToString("N"));
        CWCopilotDataPaths paths = new(root, root, true);
        try
        {
            new AgentTxSafetyStore(paths.MachineSettingsDirectory).MarkUnconfirmed();
            await using var app = await AgentHostApplication.CreateAsync([], paths,
                new AgentOptions(new Uri("http://127.0.0.1:0")));
            AgentStatusResponse status = app.Services.GetRequiredService<AgentRuntimeState>().GetSnapshot(null);
            Assert.Equal(AgentActivity.Faulted, status.Activity);
            Assert.Equal(AgentDeviceConnectionState.Faulted, status.Radio.ConnectionState);
            Assert.True(status.Radio.IsTransmitting);
            Assert.True(app.Services.GetRequiredService<AgentTxSafetyStore>().RequiresRecovery);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void AudioShutdownFailureDoesNotInventUnconfirmedRadioTransmission()
    {
        AgentRuntimeState state = new(TimeProvider.System);
        state.UpdateRadio(new("Synthetic radio", AgentDeviceConnectionState.Connected,
            14_060_000, "Cw", false, true, null), null);
        state.UpdateAudio(new(AgentDeviceConnectionState.Faulted, "Synthetic audio", true,
            "Synthetic audio shutdown failure"), null);
        AgentStatusResponse status = state.RequestStop(null, safeStateConfirmed: false,
            radioReceiveConfirmed: true, audioStopped: false);
        Assert.False(status.Radio.IsTransmitting);
        Assert.Equal(AgentDeviceConnectionState.Connected, status.Radio.ConnectionState);
        Assert.True(status.Audio.IsMonitoring);
        Assert.Equal(AgentActivity.Faulted, status.Activity);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartupReportsSavedConfigurationBeforeAnyHardwareAccess(bool configured)
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-readiness-" + Guid.NewGuid().ToString("N"));
        CWCopilotDataPaths paths = new(root, root, true);
        Directory.CreateDirectory(paths.MachineSettingsDirectory);
        try
        {
            await new Icom7100SettingsStore(Path.Combine(paths.MachineSettingsDirectory, "ic7100.json"))
                .SaveAsync(configured ? new(PortName: "COM999", AudioInputId: "synthetic-input",
                    AudioInputDisplayName: "Synthetic audio") : new());
            await using var app = await AgentHostApplication.CreateAsync([], paths,
                new AgentOptions(new Uri("http://127.0.0.1:0")));
            AgentStatusResponse status = app.Services.GetRequiredService<AgentRuntimeState>().GetSnapshot(null);
            Assert.Equal(configured ? AgentDeviceConnectionState.Disconnected : AgentDeviceConnectionState.NotConfigured,
                status.Radio.ConnectionState);
            Assert.Equal(status.Radio.ConnectionState, status.Audio.ConnectionState);
            Assert.Equal(AgentActivity.Idle, status.Activity);
            Assert.False(status.Audio.IsMonitoring);
            Assert.False(status.Radio.IsTransmitting);
            Assert.Null(status.Radio.FrequencyHz);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void ActiveTransmissionIsNotOverwrittenByAudioFramesAndReturnsToReceiving()
    {
        AgentRuntimeState state = new(TimeProvider.System);
        state.UpdateAudio(new(AgentDeviceConnectionState.Connected, "Synthetic audio", true, null), null);
        Assert.Equal(AgentActivity.Transmitting, state.UpdateTransmission(true, 14_060_000, "Cw", null).Activity);
        Assert.Equal(AgentActivity.Transmitting, state.UpdateAudio(
            new(AgentDeviceConnectionState.Connected, "Synthetic audio", true, null, -30, -20), null).Activity);
        Assert.Equal(AgentActivity.Receiving, state.UpdateTransmission(false, 14_060_000, "Cw", null).Activity);
        AgentStatusResponse reset = state.ResetForStationProfile("Synthetic radio", null,
            new(PortName: "COM999", AudioInputIndex: 1));
        Assert.Equal(AgentActivity.Idle, reset.Activity);
        Assert.Equal(AgentDeviceConnectionState.Disconnected, reset.Audio.ConnectionState);
        Assert.False(reset.Audio.IsMonitoring);
        Assert.Null(reset.Radio.FrequencyHz);
    }

    [Fact]
    public async Task MissingSavedAudioIsAFaultAndStopAllowsCorrectingTheConfiguration()
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-missing-audio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using AgentStationProfileStore store = new(Path.Combine(root, "profiles.json"),
                Path.Combine(root, "hardware.json"), Path.Combine(root, "operator.json"));
            await store.UpdateHardwareAsync(_ => new(AudioInputId: "synthetic-missing",
                AudioInputDisplayName: "Synthetic missing audio"));
            AgentRuntimeState state = new(TimeProvider.System);
            await using AgentAudioMonitorSession audio = new(store, new NoInputs(), new NeverCreateSampler(),
                state, new(TimeProvider.System), new(TimeProvider.System), NullLogger<AgentAudioMonitorSession>.Instance);
            AgentStatusResponse failed = await audio.StartAsync();
            Assert.Equal(AgentDeviceConnectionState.Faulted, failed.Audio.ConnectionState);
            Assert.False(failed.Audio.IsMonitoring);
            AgentStatusResponse stopped = await audio.StopAsync();
            Assert.Equal(AgentDeviceConnectionState.Disconnected, stopped.Audio.ConnectionState);
            Assert.Null(stopped.Audio.LastError);
            Assert.Equal(AgentActivity.Idle, stopped.Activity);
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class NoInputs : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() => [];
    }

    private sealed class NeverCreateSampler : IAgentAudioSamplerFactory
    {
        public IAgentAudioSampler Create(string deviceId) => throw new InvalidOperationException("Unexpected hardware access.");
    }
}
