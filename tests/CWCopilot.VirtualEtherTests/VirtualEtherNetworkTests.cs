using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.SimulatorHost;
using CWCopilot.VirtualAgent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.VirtualEtherTests;

public sealed class VirtualEtherNetworkTests
{
    private static readonly JsonSerializerOptions EtherJsonOptions =
        CreateEtherJsonOptions();

    [Fact]
    public async Task ThreeOrdinaryAgentsShareEtherWithoutSelfEchoOrCrossChannelDelivery()
    {
        await using RunningEther ether = await RunningEther.StartAsync();
        await using RunningAgent stationA = await RunningAgent.StartAsync(
            ether.Address,
            "station-a");
        await using RunningAgent stationB = await RunningAgent.StartAsync(
            ether.Address,
            "station-b");
        await using RunningAgent stationC = await RunningAgent.StartAsync(
            ether.Address,
            "station-c");
        await using RunningAgent stationD = await RunningAgent.StartAsync(
            ether.Address,
            "station-d");
        await stationD.ConfigureAsync(14_050_000);
        await ether.WaitForStationsAsync(4);
        await ether.WaitForStationFrequencyAsync("station-d", 14_050_000);

        using CancellationTokenSource decodedTimeout = new(TimeSpan.FromSeconds(10));
        Task<AgentEvent> stationBDecoded = WaitForEventAsync(
            stationB.Client,
            static item =>
                item.Type == AgentEventType.CwDecoded &&
                item.DecodedCw?.Text == "VVV DE XX0TEST",
            decodedTimeout.Token);
        await Task.Delay(200, decodedTimeout.Token);
        SendCwResponse sent = await stationA.SendAsync("VVV DE XX0TEST");

        Assert.True(sent.Accepted);
        await stationBDecoded;
        await ether.WaitForDeliveryCountAsync("station-b", 1);
        VirtualEtherDeliveriesResponse a = await ether.GetDeliveriesAsync("station-a");
        VirtualEtherDeliveriesResponse b = await ether.GetDeliveriesAsync("station-b");
        VirtualEtherDeliveriesResponse c = await ether.GetDeliveriesAsync("station-c");
        VirtualEtherDeliveriesResponse d = await ether.GetDeliveriesAsync("station-d");

        Assert.Empty(a.Deliveries);
        Assert.Equal(
            "VVV DE XX0TEST",
            Assert.Single(b.Deliveries).Text);
        Assert.Equal(
            "VVV DE XX0TEST",
            Assert.Single(c.Deliveries).Text);
        Assert.Empty(d.Deliveries);
    }

    [Fact]
    public async Task OrdinaryReceiversSeeKeyedSignalBeforeDecodeAndFanOutOnSameChannel()
    {
        await using RunningEther ether = await RunningEther.StartAsync();
        await using RunningAgent stationA = await RunningAgent.StartAsync(
            ether.Address,
            "station-a");
        await using RunningAgent stationB = await RunningAgent.StartAsync(
            ether.Address,
            "station-b");
        await using RunningAgent stationC = await RunningAgent.StartAsync(
            ether.Address,
            "station-c");
        await using RunningAgent stationD = await RunningAgent.StartAsync(
            ether.Address,
            "station-d");
        await stationD.ConfigureAsync(14_050_000);
        await ether.WaitForStationsAsync(4);
        await ether.WaitForStationFrequencyAsync("station-d", 14_050_000);

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(15));
        using CancellationTokenSource offChannelWatch =
            new(TimeSpan.FromSeconds(15));
        string text = new('E', 30);
        Task<AgentEvent> stationBSignal = WaitForEventAsync(
            stationB.Client,
            static item =>
                item.Type == AgentEventType.AudioVisualizationUpdated &&
                item.AudioVisualization?.SpectrumDbfs.Max() > -25,
            timeout.Token);
        Task<AgentEvent> stationCSignal = WaitForEventAsync(
            stationC.Client,
            static item =>
                item.Type == AgentEventType.AudioVisualizationUpdated &&
                item.AudioVisualization?.SpectrumDbfs.Max() > -25,
            timeout.Token);
        Task<AgentEvent> stationBDecoded = WaitForEventAsync(
            stationB.Client,
            item =>
                item.Type == AgentEventType.CwDecoded &&
                item.DecodedCw?.Text == text,
            timeout.Token);
        Task<AgentEvent> stationDSignal = WaitForEventAsync(
            stationD.Client,
            static item =>
                item.Type == AgentEventType.AudioVisualizationUpdated &&
                item.AudioVisualization?.SpectrumDbfs.Max() > -25,
            offChannelWatch.Token);

        Task<SendCwResponse> send = stationA.SendAsync(text);
        await ether.WaitForActiveTransmissionsAsync(1);
        VirtualEtherDeliveriesResponse bOnAir =
            await ether.GetDeliveriesAsync("station-b");
        VirtualEtherDeliveriesResponse dOffChannel =
            await ether.GetDeliveriesAsync("station-d");

        VirtualOnAirSignal onAir = Assert.Single(bOnAir.OnAirSignals ?? []);
        Assert.Equal(text, onAir.Text);
        Assert.Equal(7_030_000, onAir.FrequencyHz);
        Assert.Empty(dOffChannel.OnAirSignals ?? []);

        AgentEvent[] signalFrames = await Task.WhenAll(
            stationBSignal,
            stationCSignal);
        Assert.All(
            signalFrames,
            signalFrame =>
            {
                AgentAudioVisualizationFrame visualization =
                    Assert.IsType<AgentAudioVisualizationFrame>(
                        signalFrame.AudioVisualization);
                Assert.Equal(96, visualization.SpectrumDbfs.Length);
                Assert.InRange(visualization.RmsDbfs, -40, -10);
                int strongestBin = Array.IndexOf(
                    visualization.SpectrumDbfs,
                    visualization.SpectrumDbfs.Max());
                double strongestFrequency =
                    visualization.MinimumFrequencyHz +
                    ((visualization.MaximumFrequencyHz -
                      visualization.MinimumFrequencyHz) *
                     strongestBin /
                     (visualization.SpectrumDbfs.Length - 1d));
                Assert.InRange(strongestFrequency, 675, 725);
            });
        Assert.False(
            stationBDecoded.IsCompleted,
            "The receiver decoded before the on-air CW transmission finished.");

        SendCwResponse sent = await send;
        AgentEvent decoded = await stationBDecoded;

        Assert.True(sent.Accepted);
        Assert.Equal(text, decoded.DecodedCw?.Text);
        Assert.False(
            stationDSignal.IsCompleted,
            "An off-channel receiver rendered a keyed signal.");
        offChannelWatch.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await stationDSignal);
    }

    [Fact]
    public async Task SameFrequencyDifferentModeProducesNoKeyedAudioOrDecode()
    {
        await using RunningEther ether = await RunningEther.StartAsync();
        await using RunningAgent stationA = await RunningAgent.StartAsync(
            ether.Address,
            "station-a");
        await using RunningAgent stationB = await RunningAgent.StartAsync(
            ether.Address,
            "station-b");
        await stationB.ConfigureAsync(7_030_000, AgentRadioMode.Fm);
        await ether.WaitForStationsAsync(2);
        await ether.WaitForStationChannelAsync(
            "station-b",
            7_030_000,
            AgentRadioMode.Fm);

        using CancellationTokenSource watch = new(TimeSpan.FromSeconds(10));
        string text = new('E', 30);
        Task<AgentEvent> keyedSignal = WaitForEventAsync(
            stationB.Client,
            static item =>
                item.Type == AgentEventType.AudioVisualizationUpdated &&
                item.AudioVisualization?.SpectrumDbfs.Max() > -25,
            watch.Token);
        Task<AgentEvent> decoded = WaitForEventAsync(
            stationB.Client,
            item =>
                item.Type == AgentEventType.CwDecoded &&
                item.DecodedCw?.Text == text,
            watch.Token);

        Task<SendCwResponse> send = stationA.SendAsync(text);
        await ether.WaitForActiveTransmissionsAsync(1);
        VirtualEtherDeliveriesResponse whileTransmitting =
            await ether.GetDeliveriesAsync("station-b");

        Assert.Empty(whileTransmitting.OnAirSignals ?? []);
        Assert.False(
            keyedSignal.IsCompleted,
            "A receiver in a different mode rendered keyed audio.");
        Assert.False(
            decoded.IsCompleted,
            "A receiver in a different mode decoded CW.");

        SendCwResponse sent = await send;
        await Task.Delay(250, watch.Token);
        VirtualEtherDeliveriesResponse afterTransmission =
            await ether.GetDeliveriesAsync("station-b");

        Assert.True(sent.Accepted);
        Assert.Empty(afterTransmission.OnAirSignals ?? []);
        Assert.Empty(afterTransmission.Deliveries);
        Assert.False(
            keyedSignal.IsCompleted,
            "A receiver in a different mode rendered keyed audio.");
        Assert.False(
            decoded.IsCompleted,
            "A receiver in a different mode decoded CW.");

        watch.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await keyedSignal);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await decoded);
    }

    [Fact]
    public async Task ConcurrentTransmissionsProduceCollisionInsteadOfCleanDecode()
    {
        await using RunningEther ether = await RunningEther.StartAsync();
        await using RunningAgent stationA = await RunningAgent.StartAsync(
            ether.Address,
            "station-a");
        await using RunningAgent stationB = await RunningAgent.StartAsync(
            ether.Address,
            "station-b");
        await using RunningAgent stationC = await RunningAgent.StartAsync(
            ether.Address,
            "station-c");
        await ether.WaitForStationsAsync(3);

        Task<SendCwResponse> first = stationA.SendAsync("EEEEEEEEEEEEEEEE");
        await ether.WaitForActiveTransmissionsAsync(1);
        using CancellationTokenSource signalTimeout =
            new(TimeSpan.FromSeconds(10));
        Task<AgentEvent> collisionSpectrum = WaitForEventAsync(
            stationC.Client,
            static item => HasCollisionSpectrum(item.AudioVisualization),
            signalTimeout.Token);
        Task<SendCwResponse> second = stationB.SendAsync("TTTTTTTT");
        await ether.WaitForActiveTransmissionsAsync(2);
        VirtualEtherDeliveriesResponse onAir =
            await ether.GetDeliveriesAsync("station-c");
        Assert.Equal(2, (onAir.OnAirSignals ?? []).Count);
        Assert.All(
            onAir.OnAirSignals ?? [],
            static signal => Assert.True(signal.HasCollision));
        await collisionSpectrum;
        await Task.WhenAll(first, second);
        await ether.WaitForDeliveryCountAsync("station-c", 2);

        VirtualEtherDeliveriesResponse deliveries =
            await ether.GetDeliveriesAsync("station-c");
        Assert.Equal(2, deliveries.Deliveries.Count);
        Assert.All(
            deliveries.Deliveries,
            delivery =>
            {
                Assert.Equal(VirtualEtherDeliveryKind.Collision, delivery.Kind);
                Assert.Null(delivery.Text);
                Assert.Equal(2, delivery.TransmittingStationIds.Count);
            });
    }

    [Fact]
    public async Task StopDuringTransmissionRestoresRxAndEtherDoesNotDeliverPartialText()
    {
        await using RunningEther ether = await RunningEther.StartAsync();
        await using RunningAgent stationA = await RunningAgent.StartAsync(
            ether.Address,
            "station-a");
        await using RunningAgent stationB = await RunningAgent.StartAsync(
            ether.Address,
            "station-b");
        await ether.WaitForStationsAsync(2);

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        Task<AgentEvent> keyedSignal = WaitForEventAsync(
            stationB.Client,
            static item =>
                item.Type == AgentEventType.AudioVisualizationUpdated &&
                item.AudioVisualization?.SpectrumDbfs.Max() > -25,
            timeout.Token);
        Task<SendCwResponse> send = stationA.SendAsync(
            new string('E', 80));
        await WaitUntilAsync(
            async () => (await stationA.Client.GetStatusAsync()).Radio.IsTransmitting,
            TimeSpan.FromSeconds(3));
        await keyedSignal;
        StopResponse stop = await stationA.Client.StopAsync();
        SendCwResponse interrupted = await send;
        AgentStatusResponse restored = await stationA.Client.GetStatusAsync();
        await ether.WaitForActiveTransmissionsAsync(0);
        // Пауза между точками до STOP тоже может дать тихий спектр. Проверяем последующий кадр.
        AgentEvent idle = await WaitForEventAsync(
            stationB.Client,
            item => item.TimestampUtc >= stop.TimestampUtc &&
                item.Type == AgentEventType.AudioVisualizationUpdated &&
                item.AudioVisualization is { RmsDbfs: < -45 } frame && frame.SpectrumDbfs.Max() < -60,
            timeout.Token);

        Assert.True(stop.Accepted);
        Assert.False(interrupted.Accepted);
        Assert.True(interrupted.RadioStateRestored);
        Assert.False(restored.Radio.IsTransmitting);
        Assert.Equal(AgentActivity.Receiving, restored.Activity);
        Assert.True(idle.AudioVisualization?.RmsDbfs < -45);
        VirtualEtherDeliveriesResponse deliveries =
            await ether.GetDeliveriesAsync("station-b");
        Assert.Empty(deliveries.Deliveries);
        Assert.Empty(deliveries.OnAirSignals ?? []);
    }

    [Fact]
    public async Task RestartedAgentKeepsOnlyItsOwnSettingsAndLogbook()
    {
        await using RunningEther ether = await RunningEther.StartAsync();
        string rootA = CreateTemporaryDataRoot();
        string rootB = CreateTemporaryDataRoot();
        try
        {
            await using RunningAgent stationA = await RunningAgent.StartAsync(
                ether.Address,
                "station-a",
                rootA);
            RunningAgent stationB = await RunningAgent.StartAsync(
                ether.Address,
                "station-b",
                rootB);
            await using (stationB)
            {
                await ether.WaitForStationsAsync(2);
                await stationB.Client.UpdateOperatorProfileAsync(
                    stationB.Lease.LeaseToken,
                    new UpdateOperatorProfileRequest(
                        "XX2TEST",
                        "Synthetic B",
                        "Test QTH"));
                await stationB.Client.AppendQsoLogAsync(
                    stationB.Lease.LeaseToken,
                    new AppendQsoLogRequest(
                        DateTimeOffset.UtcNow,
                        "XX3TEST",
                        7_030_000,
                        "599",
                        "579"));
                await stationA.SendAsync("E");
                await ether.WaitForDeliveryCountAsync("station-b", 1);
            }

            await using RunningAgent restartedB = await RunningAgent.StartAsync(
                ether.Address,
                "station-b",
                rootB);
            await ether.WaitForStationReceivingAsync("station-b");
            AgentSettingsResponse bSettings = await restartedB.Client.GetSettingsAsync();
            AgentSettingsResponse aSettings = await stationA.Client.GetSettingsAsync();
            AgentLogbookResponse bLogbook = await restartedB.Client.GetLogbookAsync();
            AgentLogbookResponse aLogbook = await stationA.Client.GetLogbookAsync();

            Assert.Equal("XX2TEST", bSettings.Operator?.Callsign);
            Assert.Equal("XX0TEST", aSettings.Operator?.Callsign);
            Assert.Equal("XX3TEST", Assert.Single(bLogbook.Entries).Callsign);
            Assert.Empty(aLogbook.Entries);
            Assert.Empty((await ether.GetDeliveriesAsync("station-b")).Deliveries);
        }
        finally
        {
            DeleteTemporaryDataRoot(rootA);
            DeleteTemporaryDataRoot(rootB);
        }
    }

    [Fact]
    public void SimulatorExecutableContainsEtherOnlyAndVirtualAgentHasNoHardwareReferences()
    {
        string repository = FindRepositoryRoot();
        string simulatorProject = File.ReadAllText(Path.Combine(
            repository,
            "src",
            "CWCopilot.SimulatorHost",
            "CWCopilot.SimulatorHost.csproj"));
        string virtualAgentProject = File.ReadAllText(Path.Combine(
            repository,
            "src",
            "CWCopilot.VirtualAgent",
            "CWCopilot.VirtualAgent.csproj"));
        string simulatorProgram = File.ReadAllText(Path.Combine(
            repository,
            "src",
            "CWCopilot.SimulatorHost",
            "Program.cs"));

        Assert.Contains("CreateEther", simulatorProgram, StringComparison.Ordinal);
        Assert.DoesNotContain("--agent", simulatorProgram, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Agent", simulatorProject, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Radio", simulatorProject, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Audio", simulatorProject, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Agent", virtualAgentProject, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Radio", virtualAgentProject, StringComparison.Ordinal);
        Assert.DoesNotContain("CWCopilot.Audio", virtualAgentProject, StringComparison.Ordinal);
    }

    [Fact]
    public void OrphanedTransmissionExpiresWithoutDeliveringPartialText()
    {
        ManualTimeProvider clock = new(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        VirtualEtherState ether = new(clock);
        ether.Register(new VirtualStationRegistration(
            "station-a",
            7_030_000,
            AgentRadioMode.Cw,
            IsReceiving: true,
            InstanceId: "instance-a"));
        ether.Register(new VirtualStationRegistration(
            "station-b",
            7_030_000,
            AgentRadioMode.Cw,
            IsReceiving: true,
            InstanceId: "instance-b"));
        ether.StartTransmission(new VirtualTransmissionStartRequest(
            "station-a",
            "E",
            18,
            7_030_000,
            AgentRadioMode.Cw,
            PlannedDurationSeconds: 1));

        clock.Advance(TimeSpan.FromSeconds(7));
        VirtualEtherStatusResponse status = ether.GetStatus();

        Assert.Empty(status.ActiveTransmissions);
        Assert.Empty(ether.GetDeliveries("station-b", 0).Deliveries);
    }

    private static async Task<AgentEvent> WaitForEventAsync(
        AgentApiClient client,
        Func<AgentEvent, bool> predicate,
        CancellationToken cancellationToken)
    {
        await foreach (AgentEvent item in client
            .WatchEventsAsync(cancellationToken)
            .ConfigureAwait(false))
        {
            if (predicate(item))
            {
                return item;
            }
        }
        throw new InvalidOperationException("Agent event stream ended unexpectedly.");
    }

    private static bool HasCollisionSpectrum(
        AgentAudioVisualizationFrame? frame)
    {
        if (frame?.SpectrumDbfs is not { Length: > 1 } spectrum)
        {
            return false;
        }

        int primary = FrequencyBin(frame, 700);
        int interference = FrequencyBin(frame, 825);
        return spectrum[primary] > -35 && spectrum[interference] > -45;
    }

    private static int FrequencyBin(
        AgentAudioVisualizationFrame frame,
        double frequencyHz) =>
        Math.Clamp(
            (int)Math.Round(
                ((frequencyHz - frame.MinimumFrequencyHz) /
                 (frame.MaximumFrequencyHz - frame.MinimumFrequencyHz)) *
                (frame.SpectrumDbfs.Length - 1)),
            0,
            frame.SpectrumDbfs.Length - 1);

    private static async Task WaitUntilAsync(
        Func<Task<bool>> predicate,
        TimeSpan timeout)
    {
        using CancellationTokenSource deadline = new(timeout);
        while (!await predicate().ConfigureAwait(false))
        {
            await Task.Delay(25, deadline.Token).ConfigureAwait(false);
        }
    }

    private static string CreateTemporaryDataRoot() =>
        Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-tests",
            Guid.NewGuid().ToString("N"));

    private static void DeleteTemporaryDataRoot(string path)
    {
        string full = Path.GetFullPath(path);
        string allowed = Path.GetFullPath(
            Path.Combine(Path.GetTempPath(), "cwcopilot-tests"));
        if (!full.StartsWith(
                allowed + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to delete a non-test directory.");
        }
        if (Directory.Exists(full))
        {
            Directory.Delete(full, recursive: true);
        }
    }

    private static string FindRepositoryRoot()
    {
        string? explicitRoot = Environment.GetEnvironmentVariable(
            "CWCOPILOT_REPOSITORY_ROOT");
        string[] starts = string.IsNullOrWhiteSpace(explicitRoot)
            ? [Environment.CurrentDirectory, AppContext.BaseDirectory]
            : [explicitRoot, Environment.CurrentDirectory, AppContext.BaseDirectory];
        foreach (string start in starts)
        {
            DirectoryInfo? current = new(start);
            while (current is not null)
            {
                if (File.Exists(Path.Combine(current.FullName, "CWCopilot.sln")))
                {
                    return current.FullName;
                }
                current = current.Parent;
            }
        }
        throw new DirectoryNotFoundException("CWCopilot repository root was not found.");
    }

    private sealed class RunningEther : IAsyncDisposable
    {
        private readonly WebApplication _application;
        private readonly HttpClient _http;

        private RunningEther(WebApplication application, Uri address)
        {
            _application = application;
            Address = address;
            _http = new HttpClient
            {
                BaseAddress = address
            };
        }

        public Uri Address { get; }

        public static async Task<RunningEther> StartAsync()
        {
            WebApplication application = SimulatorHostApplication.CreateEther(
                [],
                new SimulatorHostOptions(
                    new Uri("http://127.0.0.1:0"),
                    AllowLan: false));
            await application.StartAsync();
            return new RunningEther(application, BoundAddress(application));
        }

        public async Task<VirtualEtherDeliveriesResponse> GetDeliveriesAsync(
            string stationId) =>
            await _http.GetFromJsonAsync<VirtualEtherDeliveriesResponse>(
                $"/ether/v1/stations/{stationId}/deliveries?after=0",
                EtherJsonOptions) ??
            throw new InvalidOperationException("Virtual Ether returned no delivery state.");

        public async Task WaitForStationsAsync(int count) =>
            await WaitUntilAsync(
                async () =>
                    (await GetStatusAsync()).Stations.Count == count,
                TimeSpan.FromSeconds(5));

        public async Task WaitForStationReceivingAsync(string stationId) =>
            await WaitUntilAsync(
                async () =>
                    (await GetStatusAsync()).Stations.Any(station =>
                        station.StationId == stationId &&
                        station.IsReceiving),
                TimeSpan.FromSeconds(5));

        public async Task WaitForStationFrequencyAsync(
            string stationId,
            long frequencyHz) =>
            await WaitUntilAsync(
                async () =>
                    (await GetStatusAsync()).Stations.Any(station =>
                        station.StationId == stationId &&
                        station.FrequencyHz == frequencyHz),
                TimeSpan.FromSeconds(5));

        public async Task WaitForStationChannelAsync(
            string stationId,
            long frequencyHz,
            AgentRadioMode mode) =>
            await WaitUntilAsync(
                async () =>
                    (await GetStatusAsync()).Stations.Any(station =>
                        station.StationId == stationId &&
                        station.FrequencyHz == frequencyHz &&
                        station.Mode == mode),
                TimeSpan.FromSeconds(5));

        public async Task WaitForDeliveryCountAsync(string stationId, int count) =>
            await WaitUntilAsync(
                async () =>
                    (await GetDeliveriesAsync(stationId)).Deliveries.Count >= count,
                TimeSpan.FromSeconds(10));

        public async Task WaitForActiveTransmissionsAsync(int count) =>
            await WaitUntilAsync(
                async () =>
                    (await GetStatusAsync()).ActiveTransmissions.Count == count,
                TimeSpan.FromSeconds(5));

        public async ValueTask DisposeAsync()
        {
            _http.Dispose();
            await _application.StopAsync();
            await _application.DisposeAsync();
        }

        private async Task<VirtualEtherStatusResponse> GetStatusAsync() =>
            await _http.GetFromJsonAsync<VirtualEtherStatusResponse>(
                "/ether/v1/status",
                EtherJsonOptions) ??
            throw new InvalidOperationException("Virtual Ether returned no status.");
    }

    private sealed class RunningAgent : IAsyncDisposable
    {
        private readonly WebApplication _application;
        private readonly HttpClient _commands;
        private readonly HttpClient _events;
        private readonly bool _ownsDataRoot;
        private bool _disposed;

        private RunningAgent(
            WebApplication application,
            Uri address,
            string dataRoot,
            bool ownsDataRoot)
        {
            _application = application;
            _commands = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(30)
            };
            _events = new HttpClient
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            Client = new AgentApiClient(
                _commands,
                address,
                clientInstance: "virtual-network-test",
                eventHttpClient: _events);
            DataRoot = dataRoot;
            _ownsDataRoot = ownsDataRoot;
        }

        public AgentApiClient Client { get; }

        public OperatorLeaseResponse Lease { get; private set; } = null!;

        public string DataRoot { get; }

        public static async Task<RunningAgent> StartAsync(
            Uri ether,
            string stationId,
            string? dataRoot = null)
        {
            bool ownsDataRoot = dataRoot is null;
            dataRoot ??= CreateTemporaryDataRoot();
            VirtualAgentOptions options = new(
                new Uri("http://127.0.0.1:0"),
                ether,
                stationId,
                dataRoot);
            WebApplication application = VirtualAgentHostApplication.Create([], options);
            await application.StartAsync();
            RunningAgent running = new(
                application,
                BoundAddress(application),
                dataRoot,
                ownsDataRoot);
            running.Lease = await running.Client.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest($"controller-{stationId}", 60));
            return running;
        }

        public async Task ConfigureAsync(
            long frequencyHz,
            AgentRadioMode mode = AgentRadioMode.Cw)
        {
            await Client.ConfigureReceiveAsync(
                Lease.LeaseToken,
                new ConfigureReceiveRequest(frequencyHz, mode));
        }

        public Task<SendCwResponse> SendAsync(string text) =>
            Client.SendCwAsync(
                Lease.LeaseToken,
                new SendCwRequest(
                    text,
                    48,
                    7_030_000,
                    13,
                    AgentProtocol.ManualCwConfirmation));

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
            _commands.Dispose();
            _events.Dispose();
            await _application.StopAsync();
            await _application.DisposeAsync();
            if (_ownsDataRoot)
            {
                DeleteTemporaryDataRoot(DataRoot);
            }
        }
    }

    private static Uri BoundAddress(WebApplication application)
    {
        IServer server = application.Services.GetRequiredService<IServer>();
        IServerAddressesFeature? addresses =
            server.Features.Get<IServerAddressesFeature>();
        return new Uri(Assert.Single(addresses?.Addresses ?? []));
    }

    private static JsonSerializerOptions CreateEtherJsonOptions()
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class ManualTimeProvider(DateTimeOffset current) : TimeProvider
    {
        private DateTimeOffset _current = current;

        public override DateTimeOffset GetUtcNow() => _current;

        public void Advance(TimeSpan duration) => _current += duration;
    }
}
