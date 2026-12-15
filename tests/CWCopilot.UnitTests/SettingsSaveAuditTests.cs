using System.Reflection;
using CWCopilot.Agent.Client;
using CWCopilot.Agent.Training;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class SettingsSaveAuditTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void TrainingDiscoveryReportsAvailableVirtualHardwareAndStillReportsInjectedDisconnects(
        bool catDisconnected, bool audioDisconnected)
    {
        using TrainingRadio radio = new(new("synthetic-readiness", new Uri("http://127.0.0.1:1"), null, false))
        {
            CatDisconnected = catDisconnected,
            AudioDisconnected = audioDisconnected
        };
        AgentHardwareDiscoveryResponse discovery = new(
            radio.Discover().Select(static port => port.PortName).ToArray(),
            radio.DiscoverActiveDevices().Select(static input => new AgentAudioInputOption(input.Id, input.DisplayName, input.IsDefault)).ToArray(),
            TrainingRadio.PortId, 19200, TrainingRadio.AudioId);
        using Fixture fixture = new();
        typeof(SettingsWindowViewModel).GetMethod("ApplyHardwareDiscovery", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(fixture.Model, [discovery]);
        Assert.Equal(TrainingRadio.PortId, fixture.Model.SelectedHardwarePort);
        Assert.Equal(TrainingRadio.AudioId, fixture.Model.SelectedHardwareAudioInputId);
        Assert.Equal(UiText.Get(catDisconnected || audioDisconnected ? "HardwareSelectionUnavailable" : "HardwareSelectionSaved"),
            fixture.Model.HardwareSelectionStatus);
        Assert.Empty(fixture.Api.Writes);
    }

    [Fact]
    public async Task SavingOnlyLocalPreferencesDoesNotTakeControlOrDisarmStation()
    {
        using Fixture fixture = new();
        await fixture.Model.LoadAsync();
        Assert.True(fixture.Model.LastOperationSucceeded);
        fixture.Model.CwWordsPerMinuteText = "23";
        Assert.True(await fixture.Model.SaveAllAsync());
        Assert.Empty(fixture.Api.Writes);
    }

    [Fact]
    public async Task OperatorEditDoesNotRewriteTransmitPolicyAndEquivalentTextIsANoOp()
    {
        using Fixture fixture = new();
        await fixture.Model.LoadAsync();
        fixture.Model.Callsign = " xx0test ";
        await fixture.Model.SaveAsync();
        Assert.True(fixture.Model.LastOperationSucceeded);
        Assert.Empty(fixture.Api.Writes);
        fixture.Model.Callsign = "XX1TEST";
        await fixture.Model.SaveAsync();
        Assert.True(fixture.Model.LastOperationSucceeded);
        Assert.Equal("XX1TEST", fixture.Api.Operator.Callsign);
        Assert.DoesNotContain(nameof(IAgentApiClient.UpdateTransmitBandsAsync), fixture.Api.Writes);
        Assert.DoesNotContain(nameof(IAgentApiClient.UpdateHardwareProfileAsync), fixture.Api.Writes);
    }

    [Fact]
    public async Task InvalidHardwarePreflightDoesNotSaveTheEditedOperator()
    {
        using Fixture fixture = new();
        await fixture.Model.LoadAsync();
        fixture.Model.Callsign = "XX1TEST";
        fixture.Model.HardwareBaudRateText = "invalid";
        await fixture.Model.SaveAsync();
        Assert.False(fixture.Model.LastOperationSucceeded);
        Assert.Empty(fixture.Api.Writes);
        Assert.Equal("XX0TEST", fixture.Api.Operator.Callsign);
    }

    [Fact]
    public async Task SavingHardwareAndTransmitPermissionsTogetherPreservesBothEdits()
    {
        using Fixture fixture = new();
        await fixture.Model.LoadAsync();
        fixture.Model.SelectedHardwarePort = "COM998";
        fixture.Model.SelectedHardwareAudioInputId = "synthetic-new-input";
        foreach (TransmitBandSelectionItem band in fixture.Model.TransmitBands)
            band.IsSelected = band.Name == "40 m";
        TransmitBandSelectionItem selected = fixture.Model.TransmitBands.Single(band => band.IsSelected);
        selected.MaximumPowerPercent = 20;
        int requestedPower = selected.MaximumRfPowerLevel;
        await fixture.Model.SaveAsync();
        Assert.True(fixture.Model.LastOperationSucceeded);
        Assert.Equal("COM998", fixture.Api.Hardware.PortName);
        Assert.Equal("synthetic-new-input", fixture.Api.AudioId);
        Assert.Equal(["40 m"], fixture.Api.Hardware.AllowedTransmitBands);
        Assert.Equal(requestedPower, Assert.Single(fixture.Api.Hardware.TransmitBandPowerLimits!).MaximumRfPowerLevel);
        Assert.DoesNotContain(nameof(IAgentApiClient.UpdateOperatorProfileAsync), fixture.Api.Writes);
        fixture.Api.Writes.Clear();
        await fixture.Model.SaveAsync();
        Assert.True(fixture.Model.LastOperationSucceeded);
        Assert.Empty(fixture.Api.Writes);
    }

    [Fact]
    public async Task DeviceDisappearingDuringSaveDoesNotCommitTheOperatorFirst()
    {
        using Fixture fixture = new();
        await fixture.Model.LoadAsync();
        fixture.Model.Callsign = "XX1TEST";
        fixture.Model.SelectedHardwarePort = "COM998";
        fixture.Api.RejectHardware = true;
        await fixture.Model.SaveAsync();
        Assert.False(fixture.Model.LastOperationSucceeded);
        Assert.Equal("XX0TEST", fixture.Api.Operator.Callsign);
        Assert.DoesNotContain(nameof(IAgentApiClient.UpdateOperatorProfileAsync), fixture.Api.Writes);
        Assert.Contains(nameof(IAgentApiClient.ReleaseLeaseAsync), fixture.Api.Writes);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "cwcopilot-settings-save-" + Guid.NewGuid().ToString("N"));
        public SettingsApi Api { get; }
        public SettingsWindowViewModel Model { get; }
        public Fixture()
        {
            Directory.CreateDirectory(_root);
            IAgentApiClient client = DispatchProxy.Create<IAgentApiClient, SettingsApi>();
            Api = (SettingsApi)client;
            Model = new(client, aiSettingsStore: new(Path.Combine(_root, "ai.json")),
                aiCredentialStore: new NoSecrets(), cwStylePreferencesStore: new(Path.Combine(_root, "cw.json")));
        }
        public void Dispose() { Model.Dispose(); Directory.Delete(_root, true); }
    }

    private sealed class NoSecrets : IAiCredentialStore
    {
        public bool Exists(string credentialId) => false;
        public string? Read(string credentialId) => null;
        public void Save(string credentialId, string secret) => throw new InvalidOperationException("Unexpected secret write.");
        public void Delete(string credentialId) => throw new InvalidOperationException("Unexpected secret delete.");
    }

    public class SettingsApi : DispatchProxy
    {
        public List<string> Writes { get; } = [];
        public AgentOperatorProfile Operator { get; private set; } = new("XX0TEST", null, null, null, null, null);
        public AgentHardwareSettings Hardware { get; private set; } = new("Synthetic radio", "COM999", 19200,
            "Synthetic input", true, ["20 m"], [new("20 m", 25)]);
        public string AudioId { get; private set; } = "synthetic-input";
        public bool RejectHardware { get; set; }
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod!.Name)
            {
                case nameof(IAgentApiClient.GetSettingsAsync):
                    return Task.FromResult(new AgentSettingsResponse(Operator, Hardware));
                case nameof(IAgentApiClient.GetHardwareDiscoveryAsync):
                    return Task.FromResult(new AgentHardwareDiscoveryResponse(["COM999", "COM998"],
                        [new(AudioId, "Synthetic input", true), new("synthetic-new-input", "Synthetic new input", false)],
                        Hardware.PortName, Hardware.BaudRate, AudioId));
                case nameof(IAgentApiClient.GetDiagnosticsAsync):
                    return Task.FromResult(new AgentDiagnosticsResponse([]));
                case nameof(IAgentApiClient.AcquireLeaseAsync):
                    Writes.Add(targetMethod.Name);
                    return Task.FromResult(new OperatorLeaseResponse("synthetic-lease", "Synthetic settings", DateTimeOffset.UtcNow.AddSeconds(30)));
                case nameof(IAgentApiClient.ReleaseLeaseAsync):
                    Writes.Add(targetMethod.Name);
                    return Task.CompletedTask;
                case nameof(IAgentApiClient.UpdateHardwareProfileAsync):
                    Writes.Add(targetMethod.Name);
                    if (RejectHardware) return Task.FromException<AgentHardwareSettings>(new HttpRequestException("Synthetic device unavailable."));
                    UpdateHardwareProfileRequest hardware = (UpdateHardwareProfileRequest)args![1]!;
                    Hardware = Hardware with { PortName = hardware.PortName, BaudRate = hardware.BaudRate };
                    AudioId = hardware.AudioInputId;
                    return Task.FromResult(Hardware);
                case nameof(IAgentApiClient.UpdateOperatorProfileAsync):
                    Writes.Add(targetMethod.Name);
                    UpdateOperatorProfileRequest profile = (UpdateOperatorProfileRequest)args![1]!;
                    Operator = new(profile.Callsign, profile.Name, profile.Qth, profile.Locator, profile.Country, profile.City);
                    return Task.FromResult(Operator);
                case nameof(IAgentApiClient.UpdateTransmitBandsAsync):
                    Writes.Add(targetMethod.Name);
                    UpdateTransmitBandsRequest bands = (UpdateTransmitBandsRequest)args![1]!;
                    Hardware = Hardware with { AllowedTransmitBands = bands.BandNames, TransmitBandPowerLimits = bands.PowerLimits };
                    return Task.FromResult(Hardware);
                default: throw new InvalidOperationException("Unexpected API call: " + targetMethod.Name);
            }
        }
    }
}

