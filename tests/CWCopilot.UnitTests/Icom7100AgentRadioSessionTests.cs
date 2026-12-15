using System.Text.Json;
using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Radio.Icom.Civ;
using CWCopilot.Radio.Xiegu.X6100;
using CWCopilot.Storage.Settings;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.UnitTests;

public sealed class Icom7100AgentRadioSessionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownCannotOvertakePreflightAndAcceptedShutdownPreventsAnyLaterTransmit(bool robot)
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "radio.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            FakeCivTransport transport = new(
            [
                FrequencyResponse(14_060_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x03, 0x01]),
                LevelResponse(0x03, 0),
                TransceiverStatus(false),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
            ]);
            await using Icom7100AgentRadioSession session = CreateSession(store, new FakeTransportFactory(transport));
            await session.ConnectAsync();
            transport.BlockNextStatusRead = true;
            using CancellationTokenSource cancellation = new(TimeSpan.FromSeconds(5));
            SendCwRequest request = new("E", 20, 14_060_000, 25,
                robot ? AgentProtocol.QsoRobotCwConfirmation : AgentProtocol.ManualCwConfirmation);
            Task<SendCwResponse> transmit = robot ? session.SendRobotCwAsync(request, cancellation.Token)
                : session.SendCwAsync(request, cancellation.Token);
            await transport.TransmitStatusReadStarted.Task.WaitAsync(cancellation.Token);
            Assert.False(session.TryBeginShutdown());
            Assert.DoesNotContain(transport.Requests, frame => frame.Command == 0x17);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => transmit);
            Assert.True(session.TryBeginShutdown());
            int callsBeforeRejectedTransmit = transport.Requests.Count;
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.SendCwAsync(request with { Confirmation = AgentProtocol.ManualCwConfirmation }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.SendRobotCwAsync(request with { Confirmation = AgentProtocol.QsoRobotCwConfirmation }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.ConfigureReceiveAsync(new(7_030_000, AgentRadioMode.Cw)));
            Assert.Equal(callsBeforeRejectedTransmit, transport.Requests.Count);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task ExternalTransmitPreventsTuningBeforeAnyMutation()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "radio.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            FakeCivTransport transport = new(
            [
                FrequencyResponse(14_060_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x03, 0x01]),
                LevelResponse(0x03, 0),
                TransceiverStatus(isTransmitting: false),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
                TransceiverStatus(isTransmitting: true)
            ]);
            await using Icom7100AgentRadioSession session = CreateSession(store, new FakeTransportFactory(transport));
            await session.ConnectAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.ConfigureReceiveAsync(new(7_030_000, AgentRadioMode.Cw)));
            Assert.True(session.SafeRxUnconfirmed);
            Assert.False(session.TryBeginShutdown());
            Assert.DoesNotContain(transport.Requests, request => request.Command is 0x05 or 0x06 or 0x17);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task CatConnectionPreservesIndependentAudioMonitoring()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "radio.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            using AgentStationProfileStore stations = CreateStationStore(directory, store.FilePath);
            AgentRuntimeState state = new(TimeProvider.System);
            state.UpdateAudio(new(AgentDeviceConnectionState.Connected, "Synthetic audio", true, null), null);
            FakeCivTransport transport = new(
            [
                FrequencyResponse(14_060_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x03, 0x01]),
                new CivFrame(0xE0, 0x88, 0x14, [0x03, 0x00, 0x00]),
                TransceiverStatus(isTransmitting: false),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
            ]);
            await using Icom7100AgentRadioSession session = new(stations, new FakeTransportFactory(transport),
                state, new(TimeProvider.System), new(TimeProvider.System), TimeProvider.System,
                NullLogger<Icom7100AgentRadioSession>.Instance);
            AgentStatusResponse connected = await session.ConnectAsync();
            Assert.Equal(AgentDeviceConnectionState.Connected, connected.Radio.ConnectionState);
            Assert.True(connected.Audio.IsMonitoring);
            Assert.Equal(AgentDeviceConnectionState.Connected, connected.Audio.ConnectionState);
            Assert.Equal(AgentActivity.Receiving, connected.Activity);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task X6100ConnectConfigureReadBackAndDisconnectRestoresWithoutTx()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "radio.json"));
            await store.SaveAsync(
                new Icom7100Settings(
                    PortName: "COM999",
                    AudioInputDisplayName: "Synthetic X6100 Audio"));
            AgentStationProfileStore stations = CreateStationStore(directory, store.FilePath);
            AgentStationProfilesResponse profiles = await stations.GetProfilesAsync();
            await stations.UpdateIdentityAsync(
                profiles.ActiveProfileId,
                "Synthetic X6100",
                AgentStationProfileStore.XieguX6100ModelId);
            FakeCivTransport transport = new(
            [
                X6100Identity(),
                X6100FrequencyResponse(14_050_000),
                X6100ModeResponse(RadioMode.Cw, filter: 2),
                X6100SquelchResponse(0),
                TransceiverStatus(false, 0xA4),
                TransceiverStatus(false, 0xA4),
                Acknowledgement(0xA4),
                Acknowledgement(0xA4),
                Acknowledgement(0xA4),
                X6100FrequencyResponse(50_100_000),
                X6100ModeResponse(RadioMode.Fm, filter: 1),
                X6100SquelchResponse(25),
                TransceiverStatus(false, 0xA4),
                Acknowledgement(0xA4),
                Acknowledgement(0xA4),
                Acknowledgement(0xA4),
                X6100FrequencyResponse(14_050_000),
                X6100ModeResponse(RadioMode.Cw, filter: 2),
                X6100SquelchResponse(0)
            ]);
            await using Icom7100AgentRadioSession session = CreateSession(
                stations,
                new FakeTransportFactory(transport));

            AgentStatusResponse connected = await session.ConnectAsync();
            AgentStatusResponse configured = await session.ConfigureReceiveAsync(
                new ConfigureReceiveRequest(
                    50_100_000,
                    AgentRadioMode.Fm,
                    Filter: 1,
                    SquelchLevel: 25));
            AgentStatusResponse disconnected = await session.DisconnectAsync();

            Assert.Equal("Xiegu X6100", connected.Radio.Model);
            Assert.Equal(50_100_000, configured.Radio.FrequencyHz);
            Assert.Equal("Fm", configured.Radio.Mode);
            Assert.Equal(
                AgentDeviceConnectionState.Disconnected,
                disconnected.Radio.ConnectionState);
            Assert.Equal(
                [0x1D, 0x03, 0x04, 0x14, 0x1C, 0x1C, 0x05, 0x06, 0x14, 0x03, 0x04, 0x14,
                    0x1C, 0x05, 0x06, 0x14, 0x03, 0x04, 0x14],
                transport.Requests.Select(static request => request.Command).ToArray());
            Assert.DoesNotContain(
                transport.Requests,
                static request => request.Command is 0x17 or 0x1A);
            Assert.True(transport.WasDisposed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task X6100RejectsUnsupportedBandAndDataWithoutCatMutation()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "radio.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            AgentStationProfileStore stations = CreateStationStore(directory, store.FilePath);
            AgentStationProfilesResponse profiles = await stations.GetProfilesAsync();
            await stations.UpdateIdentityAsync(
                profiles.ActiveProfileId,
                "Synthetic X6100",
                AgentStationProfileStore.XieguX6100ModelId);
            FakeCivTransport transport = new(
            [
                X6100Identity(),
                X6100FrequencyResponse(14_050_000),
                X6100ModeResponse(RadioMode.Cw, filter: 1),
                X6100SquelchResponse(0),
                TransceiverStatus(false, 0xA4)
            ]);
            await using Icom7100AgentRadioSession session = CreateSession(
                stations,
                new FakeTransportFactory(transport));
            await session.ConnectAsync();
            int requestsAfterConnect = transport.Requests.Count;

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                session.ConfigureReceiveAsync(
                    new ConfigureReceiveRequest(
                        144_050_000,
                        AgentRadioMode.Cw,
                        Filter: 1,
                        SquelchLevel: 0)));
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
                session.ConfigureReceiveAsync(
                    new ConfigureReceiveRequest(
                        14_050_000,
                        AgentRadioMode.Data,
                        Filter: 1,
                        SquelchLevel: 0)));

            Assert.Equal(requestsAfterConnect, transport.Requests.Count);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
    [Fact]
    public async Task ConnectReadsRadioStateAndDoesNotExposePrivateTransportSettings()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "ic7100.json"));
            await store.SaveAsync(
                new Icom7100Settings(
                    PortName: "COM999",
                    AudioInputDisplayName: "Synthetic USB Audio"));
            FakeCivTransport transport = new(
            [
                FrequencyResponse(14_060_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x03, 0x01]),
                new CivFrame(0xE0, 0x88, 0x14, [0x03, 0x00, 0x00]),
                TransceiverStatus(isTransmitting: false),
                new CivFrame(0xE0, 0x88, 0x0F, [0x01]),
            ]);
            await using Icom7100AgentRadioSession session = CreateSession(
                store,
                new FakeTransportFactory(transport));

            AgentStatusResponse status = await session.ConnectAsync();

            Assert.Equal(AgentDeviceConnectionState.Connected, status.Radio.ConnectionState);
            Assert.Equal(14_060_000, status.Radio.FrequencyHz);
            Assert.Equal("Cw", status.Radio.Mode);
            Assert.Equal("Split", status.Radio.SplitMode);
            Assert.Equal("Synthetic USB Audio", status.Audio.InputDisplayName);
            Assert.True(transport.WasOpened);
            string publicJson = JsonSerializer.Serialize(status);
            Assert.DoesNotContain("COM999", publicJson, StringComparison.Ordinal);
            Assert.DoesNotContain(directory, publicJson, StringComparison.OrdinalIgnoreCase);

            AgentStatusResponse disconnected = await session.DisconnectAsync();
            Assert.Equal(
                AgentDeviceConnectionState.Disconnected,
                disconnected.Radio.ConnectionState);
            Assert.True(transport.WasDisposed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TransportFailureReturnsSanitizedPublicError()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "ic7100.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            FakeCivTransport transport = new(
                new IOException("Synthetic failure at COM999 and " + Path.Combine(directory, "synthetic-device.tmp")));
            await using Icom7100AgentRadioSession session = CreateSession(
                store,
                new FakeTransportFactory(transport));

            AgentStatusResponse status = await session.ConnectAsync();

            Assert.Equal(AgentDeviceConnectionState.Faulted, status.Radio.ConnectionState);
            Assert.Equal(
                "Communication with the IC-7100 COM port failed.",
                status.Radio.LastError);
            Assert.DoesNotContain("COM999", status.Radio.LastError, StringComparison.Ordinal);
            Assert.True(transport.WasDisposed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MissingSettingsDoesNotOpenTransport()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "missing.json"));
            FakeTransportFactory factory = new(new FakeCivTransport([]));
            await using Icom7100AgentRadioSession session = CreateSession(store, factory);

            AgentStatusResponse status = await session.ConnectAsync();

            Assert.Equal(AgentDeviceConnectionState.NotConfigured, status.Radio.ConnectionState);
            Assert.False(factory.WasCalled);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task ConfigureReceiveReadsBackAndRestoresInitialStateOnDisconnect()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "ic7100.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            FakeCivTransport transport = new(
            [
                FrequencyResponse(14_074_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x01, 0x02]),
                new CivFrame(0xE0, 0x88, 0x14, [0x03, 0x00, 0x64]),
                TransceiverStatus(isTransmitting: false),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
                TransceiverStatus(isTransmitting: false),
                Acknowledgement(),
                Acknowledgement(),
                Acknowledgement(),
                FrequencyResponse(144_550_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x05, 0x01]),
                new CivFrame(0xE0, 0x88, 0x14, [0x03, 0x00, 0x00]),
                new CivFrame(0xE0, 0x88, 0x0F, [0x12]),
                TransceiverStatus(false),
                Acknowledgement(),
                Acknowledgement(),
                Acknowledgement(),
                FrequencyResponse(14_074_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x01, 0x02]),
                LevelResponse(0x03, 64)
            ]);
            await using Icom7100AgentRadioSession session = CreateSession(
                store,
                new FakeTransportFactory(transport));
            await session.ConnectAsync();

            AgentStatusResponse configured = await session.ConfigureReceiveAsync(
                new ConfigureReceiveRequest(
                    144_550_000,
                    AgentRadioMode.Fm,
                    Filter: 1,
                    SquelchLevel: 0));
            AgentStatusResponse disconnected = await session.DisconnectAsync();

            Assert.Equal(144_550_000, configured.Radio.FrequencyHz);
            Assert.Equal("Fm", configured.Radio.Mode);
            Assert.Equal("DupPlus", configured.Radio.SplitMode);
            Assert.Equal(AgentDeviceConnectionState.Disconnected, disconnected.Radio.ConnectionState);
            Assert.Equal(
                [0x03, 0x04, 0x14, 0x1C, 0x0F, 0x1C, 0x05, 0x06, 0x14, 0x03, 0x04, 0x14, 0x0F, 0x1C, 0x05, 0x06, 0x14, 0x03, 0x04, 0x14],
                transport.Requests.Select(static request => request.Command).ToArray());
            Assert.Equal(
                Icom7100Civ.CreateSetFrequencyFrame(new RadioFrequency(14_074_000)).Data.ToArray(),
                transport.Requests[14].Data.ToArray());
            Assert.Equal([0x01, 0x02], transport.Requests[15].Data.ToArray());
            Assert.Equal([0x03, 0x00, 0x64], transport.Requests[16].Data.ToArray());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CwReportsPeakMetersAndRestoresRadio(bool robot)
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "ic7100.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            FakeCivTransport transport = new(
            [
                FrequencyResponse(14_174_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x01, 0x02]),
                LevelResponse(0x03, 0),
                TransceiverStatus(isTransmitting: false),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
                TransceiverStatus(isTransmitting: false),
                .. CwStateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
                Acknowledgement(), Acknowledgement(), Acknowledgement(),
                Acknowledgement(), Acknowledgement(),
                .. CwStateResponses(14_060_000, 0x03, 0x01, 0x01, 255, 13),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
                Acknowledgement(),
                TransceiverStatus(isTransmitting: true),
                new CivFrame(0xE0, 0x88, 0x15, [0x11, 0x00, 0x00]),
                TransceiverStatus(true),
                new CivFrame(0xE0, 0x88, 0x15, [0x11, 0x01, 0x43]),
                new CivFrame(0xE0, 0x88, 0x15, [0x12, 0x00, 0x48]),
                TransceiverStatus(true),
                new CivFrame(0xE0, 0x88, 0x15, [0x11, 0x00, 0x11]),
                new CivFrame(0xE0, 0x88, 0x15, [0x12, 0x00, 0x80]),
                TransceiverStatus(isTransmitting: false),
                Acknowledgement(), Acknowledgement(), Acknowledgement(),
                Acknowledgement(), Acknowledgement(), Acknowledgement(),
                .. CwStateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25)
            ]);
            AgentRuntimeState runtime = new(TimeProvider.System);
            using AgentStationProfileStore stations = CreateStationStore(directory, store.FilePath);
            await using Icom7100AgentRadioSession session = new(stations, new FakeTransportFactory(transport),
                runtime, new(TimeProvider.System), new(TimeProvider.System), TimeProvider.System,
                NullLogger<Icom7100AgentRadioSession>.Instance);
            await session.ConnectAsync();

            SendCwRequest request = new("E", 48, 14_060_000, 13,
                robot ? AgentProtocol.QsoRobotCwConfirmation : AgentProtocol.ManualCwConfirmation);
            SendCwResponse response = robot ? await session.SendRobotCwAsync(request) : await session.SendCwAsync(request);
            AgentTxMeter meter = Assert.IsType<AgentTxMeter>(runtime.GetSnapshot(null).TxMeter);
            Assert.Equal(14_060_000, meter.VfoHz);
            Assert.False(meter.IsActive);
            Assert.Equal("Simplex", meter.SplitMode);

            Assert.True(response.Accepted);
            Assert.True(response.RadioStateRestored);
            Assert.Equal(50d, meter.PoPercent);
            Assert.Equal(2d, meter.Swr);
            Assert.Equal(3, meter.PoSamples);
            Assert.Equal(2, meter.SwrSamples);
            Assert.All(transport.Requests.Where(r => r.Command == 0x0F), r => Assert.True(r.Data.IsEmpty));
            Assert.Equal(new byte[] { 0x11, 0x11, 0x12, 0x11, 0x12 },
                transport.Requests.Where(r => r.Command == 0x15).Select(r => Assert.Single(r.Data.ToArray())));
            Assert.False(transport.WasDisposed);

            await session.DisconnectAsync();
            Assert.True(transport.WasDisposed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task StopDuringRobotCwReturnsControlledCancellationAfterRestore()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "ic7100.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            FakeCivTransport transport = new(
            [
                FrequencyResponse(14_174_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x01, 0x02]),
                LevelResponse(0x03, 0),
                TransceiverStatus(isTransmitting: false),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
                TransceiverStatus(isTransmitting: false),
                .. CwStateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
                Acknowledgement(), Acknowledgement(), Acknowledgement(),
                Acknowledgement(), Acknowledgement(),
                .. CwStateResponses(14_060_000, 0x03, 0x01, 0x01, 85, 13),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
                Acknowledgement(),
                Acknowledgement(), TransceiverStatus(isTransmitting: false),
                Acknowledgement(), Acknowledgement(),
                Acknowledgement(), Acknowledgement(), Acknowledgement(),
                .. CwStateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
                // Если отменённая отправка успела восстановить радио, отдельный STOP снова проверяет RX.
                Acknowledgement(), TransceiverStatus(isTransmitting: false)
            ], blockFirstTransmitStatusRead: true);
            await using Icom7100AgentRadioSession session = CreateSession(
                store,
                new FakeTransportFactory(transport));
            await session.ConnectAsync();

            Task<SendCwResponse> send = session.SendRobotCwAsync(
                new SendCwRequest(
                    "CQ DE XX0TEST K",
                    WordsPerMinute: 20,
                    FrequencyHz: 14_060_000,
                    RfPowerLevel: 13,
                    AgentProtocol.QsoRobotCwConfirmation));
            Task statusRead = transport.TransmitStatusReadStarted.Task;
            Task firstCompleted = await Task.WhenAny(
                statusRead,
                send,
                Task.Delay(TimeSpan.FromSeconds(5)));
            if (ReferenceEquals(firstCompleted, send))
            {
                await send;
            }

            Assert.Same(statusRead, firstCompleted);

            await session.RequestStopTransmissionAsync();
            SendCwResponse response = await send.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(response.Accepted);
            Assert.True(response.RadioStateRestored);
            Assert.False(transport.WasDisposed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task RequestCancellationDuringRobotCwStopsAndRestoresRadio()
    {
        string directory = CreateTemporaryDirectory();
        try
        {
            Icom7100SettingsStore store = new(Path.Combine(directory, "ic7100.json"));
            await store.SaveAsync(new Icom7100Settings(PortName: "COM999"));
            FakeCivTransport transport = new(
            [
                FrequencyResponse(14_174_000),
                new CivFrame(0xE0, 0x88, 0x04, [0x01, 0x02]),
                LevelResponse(0x03, 0),
                TransceiverStatus(isTransmitting: false),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
                TransceiverStatus(isTransmitting: false),
                .. CwStateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25),
                Acknowledgement(), Acknowledgement(), Acknowledgement(),
                Acknowledgement(), Acknowledgement(),
                .. CwStateResponses(14_060_000, 0x03, 0x01, 0x01, 85, 13),
                new CivFrame(0xE0, 0x88, 0x0F, [0x00]),
                Acknowledgement(),
                Acknowledgement(), TransceiverStatus(isTransmitting: false),
                Acknowledgement(), Acknowledgement(),
                Acknowledgement(), Acknowledgement(), Acknowledgement(),
                .. CwStateResponses(14_174_000, 0x01, 0x02, 0x00, 128, 25)
            ], blockFirstTransmitStatusRead: true);
            await using Icom7100AgentRadioSession session = CreateSession(
                store,
                new FakeTransportFactory(transport));
            await session.ConnectAsync();
            using CancellationTokenSource requestAborted = new();

            Task<SendCwResponse> send = session.SendRobotCwAsync(
                new SendCwRequest(
                    "CQ DE XX0TEST K",
                    WordsPerMinute: 20,
                    FrequencyHz: 14_060_000,
                    RfPowerLevel: 13,
                    AgentProtocol.QsoRobotCwConfirmation),
                requestAborted.Token);
            Task statusRead = transport.TransmitStatusReadStarted.Task;
            Assert.Same(
                statusRead,
                await Task.WhenAny(statusRead, send, Task.Delay(TimeSpan.FromSeconds(5))));

            requestAborted.Cancel();
            SendCwResponse response = await send.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.False(response.Accepted);
            Assert.True(response.RadioStateRestored);
            Assert.False(transport.WasDisposed);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ManualCwValidationRejectsFrequencyOutsideCwSegment()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
            Icom7100AgentRadioSession.ValidateSendCwRequest(
                new SendCwRequest(
                    "E",
                    WordsPerMinute: 20,
                    FrequencyHz: 144_550_000,
                    RfPowerLevel: 13,
                    AgentProtocol.ManualCwConfirmation)));

        Assert.Contains(
            "reference CW segment",
            exception.Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ManualAndRobotConfirmationsCannotBeSubstituted()
    {
        SendCwRequest manual = new(
            "E",
            20,
            14_060_000,
            13,
            AgentProtocol.ManualCwConfirmation);
        SendCwRequest robot = manual with
        {
            Confirmation = AgentProtocol.QsoRobotCwConfirmation
        };

        Icom7100AgentRadioSession.ValidateSendCwRequest(manual);
        Icom7100AgentRadioSession.ValidateRobotSendCwRequest(robot);
        Assert.Throws<InvalidOperationException>(
            () => Icom7100AgentRadioSession.ValidateSendCwRequest(robot));
        Assert.Throws<InvalidOperationException>(
            () => Icom7100AgentRadioSession.ValidateRobotSendCwRequest(manual));
    }

    [Fact]
    public void ManualValidationSupportsFullRadioPowerScaleBeforeProfileInterlock()
    {
        Icom7100AgentRadioSession.ValidateSendCwRequest(
            new SendCwRequest(
                "E",
                20,
                14_060_000,
                255,
                AgentProtocol.ManualCwConfirmation));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Icom7100AgentRadioSession.ValidateSendCwRequest(
                new SendCwRequest(
                    "E",
                    20,
                    14_060_000,
                    256,
                    AgentProtocol.ManualCwConfirmation)));
    }

    private static Icom7100AgentRadioSession CreateSession(
        Icom7100SettingsStore store,
        IIcom7100SessionTransportFactory factory)
    {
        string directory = Path.GetDirectoryName(store.FilePath)!;
        AgentStationProfileStore stationStore = CreateStationStore(directory, store.FilePath);
        return CreateSession(stationStore, factory);
    }

    private static AgentStationProfileStore CreateStationStore(
        string directory,
        string legacyHardwarePath) =>
        new(
            Path.Combine(directory, "station-profiles.json"),
            legacyHardwarePath,
            Path.Combine(directory, "operator.json"));

    private static Icom7100AgentRadioSession CreateSession(
        AgentStationProfileStore stationStore,
        IIcom7100SessionTransportFactory factory)
    {
        TimeProvider timeProvider = TimeProvider.System;
        ActiveAgentStationProfile station = stationStore.GetActiveAsync().GetAwaiter().GetResult();
        AgentRuntimeState state = new(timeProvider);
        state.ResetForStationProfile(station.RadioModelName, null, station.Hardware);
        return new Icom7100AgentRadioSession(
            stationStore,
            factory,
            state,
            new OperatorLeaseManager(timeProvider),
            new AgentEventHub(timeProvider),
            timeProvider,
            NullLogger<Icom7100AgentRadioSession>.Instance);
    }

    private static string CreateTemporaryDirectory()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-agent-radio-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static CivFrame FrequencyResponse(long frequency)
    {
        CivFrame request = Icom7100Civ.CreateSetFrequencyFrame(new RadioFrequency(frequency));
        return new CivFrame(0xE0, 0x88, 0x03, request.Data.Span);
    }

    private static CivFrame Acknowledgement() => new(0xE0, 0x88, 0xFB);

    private static CivFrame Acknowledgement(byte radioAddress) =>
        new(0xE0, radioAddress, 0xFB);

    private static CivFrame X6100Identity() =>
        new(0xE0, 0xA4, 0x1D, [0x19, 0x61, 0x00]);

    private static CivFrame X6100FrequencyResponse(long frequency)
    {
        CivFrame request = X6100Civ.SetFrequency(new RadioFrequency(frequency));
        return new CivFrame(0xE0, 0xA4, 0x03, request.Data.Span);
    }

    private static CivFrame X6100ModeResponse(RadioMode mode, byte filter)
    {
        CivFrame request = X6100Civ.SetMode(mode, filter);
        return new CivFrame(0xE0, 0xA4, 0x04, request.Data.Span);
    }

    private static CivFrame X6100SquelchResponse(int level)
    {
        CivFrame request = X6100Civ.SetSquelch(level);
        return new CivFrame(0xE0, 0xA4, 0x14, request.Data.Span);
    }

    private static CivFrame TransceiverStatus(bool isTransmitting, byte address = 0x88) =>
        new(0xE0, address, 0x1C, [0x00, isTransmitting ? (byte)0x01 : (byte)0x00]);

    private static CivFrame[] CwStateResponses(
        long frequency,
        byte mode,
        byte filter,
        byte breakIn,
        int keySpeed,
        int rfPower) =>
    [
        FrequencyResponse(frequency),
        new CivFrame(0xE0, 0x88, 0x04, [mode, filter]),
        new CivFrame(0xE0, 0x88, 0x16, [0x47, breakIn]),
        LevelResponse(0x0C, keySpeed),
        LevelResponse(0x0A, rfPower)
    ];

    private static CivFrame LevelResponse(byte subcommand, int level) =>
        new(
            0xE0,
            0x88,
            0x14,
            [subcommand, (byte)(level / 100), (byte)((((level % 100) / 10) << 4) | (level % 10))]);

    private sealed class FakeTransportFactory(ICivTransport transport)
        : IIcom7100SessionTransportFactory
    {
        public bool WasCalled { get; private set; }

        public ICivTransport Create(Icom7100Settings settings)
        {
            WasCalled = true;
            return transport;
        }
    }

    private sealed class FakeCivTransport : ICivTransport
    {
        private readonly Queue<CivFrame> _responses;
        private readonly Exception? _openException;
        private readonly bool _blockFirstTransmitStatusRead;
        private int _transmitStatusReadBlocked;
        private bool _messageStarted;

        public FakeCivTransport(
            IReadOnlyList<CivFrame> responses,
            bool blockFirstTransmitStatusRead = false)
        {
            _responses = new Queue<CivFrame>(responses);
            _blockFirstTransmitStatusRead = blockFirstTransmitStatusRead;
        }

        public FakeCivTransport(Exception openException)
        {
            _openException = openException;
            _responses = [];
        }

        public bool WasOpened { get; private set; }

        public bool WasDisposed { get; private set; }
        public bool BlockNextStatusRead { get; set; }

        public List<CivFrame> Requests { get; } = [];

        public TaskCompletionSource TransmitStatusReadStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ValueTask OpenAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_openException is not null)
            {
                return ValueTask.FromException(_openException);
            }

            WasOpened = true;
            return ValueTask.CompletedTask;
        }

        public async Task<CivFrame> ExchangeAsync(
            CivFrame request,
            Func<CivFrame, bool> responsePredicate,
            TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Requests.Add(request);
            if (BlockNextStatusRead && request.Command == 0x1C)
            {
                BlockNextStatusRead = false;
                TransmitStatusReadStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            if (request.Command == 0x17 && !request.Data.Span.SequenceEqual(new byte[] { 0xFF }))
                _messageStarted = true;
            if (_blockFirstTransmitStatusRead && _messageStarted &&
                request.Command == 0x1C &&
                Interlocked.Exchange(ref _transmitStatusReadBlocked, 1) == 0)
            {
                TransmitStatusReadStarted.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            CivFrame response = _responses.Dequeue();
            Assert.True(responsePredicate(response));
            return response;
        }

        public ValueTask DisposeAsync()
        {
            WasDisposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
