using System.Text.Json;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.SimulatorHost;
using CWCopilot.VirtualAgent;
using CWCopilot.Web;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CWCopilot.IntegrationTests;

[Collection(DefaultPortCoexistenceTestGroup.Name)]
public sealed class MutualVirtualQsoAcceptanceTests
{
    private const long FrequencyHz = 7_030_000;
    private const int WordsPerMinute = 48;
    private const int RfPowerLevel = AgentProtocol.DefaultRfPowerLevel;

    [Fact]
    [Trait("Category", "Acceptance")]
    public async Task TwoIndependentWebStationsCompleteOneMirroredQsoThroughVirtualEther()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(120));
        CancellationToken cancellationToken = timeout.Token;
        await using RunningEther ether = await RunningEther.StartAsync();
        await using RunningWebStation caller = await RunningWebStation.StartAsync(
            ether.Address,
            "station-alpha",
            "XX0AAA",
            cancellationToken);
        await using RunningWebStation responder = await RunningWebStation.StartAsync(
            ether.Address,
            "station-bravo",
            "XX1BBB",
            cancellationToken);

        await caller.StartReceiveAsync(cancellationToken);
        await responder.StartReceiveAsync(cancellationToken);
        await ether.WaitForReceivingStationsAsync(
            ["station-alpha", "station-bravo"],
            cancellationToken);
        await caller.Qso.SetEnabledAsync(true, cancellationToken);
        await responder.Qso.SetEnabledAsync(true, cancellationToken);

        List<(string Station, string Text)> transmitted = [];
        Dictionary<(string Station, long Sequence), ObservedStationEvent> observed = [];

        WebQsoStatus cq = caller.Qso.PrepareCq();
        Assert.Equal(QsoSuggestionKind.CallCq, cq.Suggestion?.Kind);
        await TransmitPendingAsync(caller, cq, transmitted, cancellationToken);

        WebQsoStatus answer = await responder.WaitForSuggestionAsync(
            QsoSuggestionKind.AnswerCq,
            cancellationToken);
        CaptureEvents(caller, responder, observed);
        await TransmitPendingAsync(responder, answer, transmitted, cancellationToken);

        WebQsoStatus callerExchange = await caller.WaitForSuggestionAsync(
            QsoSuggestionKind.SendExchange,
            cancellationToken);
        CaptureEvents(caller, responder, observed);
        await TransmitPendingAsync(caller, callerExchange, transmitted, cancellationToken);

        WebQsoStatus responderExchange = await responder.WaitForSuggestionAsync(
            QsoSuggestionKind.SendExchange,
            cancellationToken);
        CaptureEvents(caller, responder, observed);
        await TransmitPendingAsync(responder, responderExchange, transmitted, cancellationToken);

        WebQsoStatus callerClosing = await caller.WaitForSuggestionAsync(
            QsoSuggestionKind.CloseQso,
            cancellationToken);
        CaptureEvents(caller, responder, observed);
        bool callerLogged = await TransmitPendingAsync(
            caller,
            callerClosing,
            transmitted,
            cancellationToken);
        Assert.True(callerLogged);

        WebQsoStatus responderClosing = await responder.WaitForSuggestionAsync(
            QsoSuggestionKind.CloseQso,
            cancellationToken);
        CaptureEvents(caller, responder, observed);

        AgentLogbookResponse callerOnlyLog =
            await caller.Agent.GetLogbookAsync(cancellationToken: cancellationToken);
        AgentLogbookResponse responderBeforeCloseLog =
            await responder.Agent.GetLogbookAsync(cancellationToken: cancellationToken);
        Assert.Equal(QsoPhase.Completed, caller.Qso.GetStatus().Phase);
        Assert.NotEqual(QsoPhase.Completed, responder.Qso.GetStatus().Phase);
        Assert.Single(callerOnlyLog.Entries);
        Assert.Empty(responderBeforeCloseLog.Entries);
        Assert.False(IsMutuallyCompleted(caller, responder));

        bool responderLogged = await TransmitPendingAsync(
            responder,
            responderClosing,
            transmitted,
            cancellationToken);
        Assert.True(responderLogged);
        await WaitUntilAsync(
            () => Task.FromResult(IsMutuallyCompleted(caller, responder)),
            TimeSpan.FromSeconds(5),
            cancellationToken);
        string finalTransmission = transmitted[^1].Text;
        await WaitUntilAsync(
            () => Task.FromResult(
                caller.Events.GetSnapshot().Any(item =>
                    item.Type == AgentEventType.CwDecoded.ToString() &&
                    string.Equals(
                        item.DecodedText,
                        finalTransmission,
                        StringComparison.Ordinal)) &&
                responder.Events.GetSnapshot().Any(item =>
                    item.Type == AgentEventType.QsoLogged.ToString())),
            TimeSpan.FromSeconds(5),
            cancellationToken);
        CaptureEvents(caller, responder, observed);

        AgentLogbookResponse callerLog =
            await caller.Agent.GetLogbookAsync(cancellationToken: cancellationToken);
        AgentLogbookResponse responderLog =
            await responder.Agent.GetLogbookAsync(cancellationToken: cancellationToken);
        AgentStatusResponse callerStatus =
            await caller.Agent.GetStatusAsync(cancellationToken);
        AgentStatusResponse responderStatus =
            await responder.Agent.GetStatusAsync(cancellationToken);

        Assert.Equal(QsoPhase.Completed, caller.Qso.GetStatus().Phase);
        Assert.Equal(QsoPhase.Completed, responder.Qso.GetStatus().Phase);
        Assert.True(IsMutuallyCompleted(caller, responder));
        AssertMirroredLogs(callerLog, responderLog);
        AssertReceiving(callerStatus);
        AssertReceiving(responderStatus);
        Assert.Equal(6, transmitted.Count);
        AssertActualTxRxEvents(observed.Values, transmitted);
    }

    [Fact]
    [Trait("Category", "Acceptance")]
    public async Task StopIsSafeAndIdempotentAcrossEveryReachableQsoPhase()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(150));
        CancellationToken cancellationToken = timeout.Token;
        await using RunningEther ether = await RunningEther.StartAsync();
        await using RunningWebStation caller = await RunningWebStation.StartAsync(
            ether.Address,
            "station-alpha",
            "XX0AAA",
            cancellationToken);
        await using RunningWebStation responder = await RunningWebStation.StartAsync(
            ether.Address,
            "station-bravo",
            "XX1BBB",
            cancellationToken);

        await caller.StartReceiveAsync(cancellationToken);
        await responder.StartReceiveAsync(cancellationToken);
        await ether.WaitForReceivingStationsAsync(
            ["station-alpha", "station-bravo"],
            cancellationToken);
        await caller.Qso.SetEnabledAsync(true, cancellationToken);
        await responder.Qso.SetEnabledAsync(true, cancellationToken);
        List<(string Station, string Text)> transmitted = [];
        List<string> checkedPhases = [];

        await StopAndAssertAsync(
            "Listening",
            caller,
            responder,
            QsoPhase.Listening,
            QsoPhase.Listening,
            expectedCallerLogs: 0,
            expectedResponderLogs: 0,
            expectMutualCompletion: false,
            checkedPhases,
            cancellationToken);

        WebQsoStatus cq = caller.Qso.PrepareCq();
        await StopAndAssertAsync(
            "Calling",
            caller,
            responder,
            QsoPhase.AwaitingCqTransmissionConfirmation,
            QsoPhase.Listening,
            0,
            0,
            false,
            checkedPhases,
            cancellationToken);
        await InterruptPendingTransmissionAsync(
            caller,
            responder,
            cq,
            cancellationToken);
        await StopAndAssertAsync(
            "Calling interrupted",
            caller,
            responder,
            QsoPhase.AwaitingCqTransmissionConfirmation,
            QsoPhase.Listening,
            0,
            0,
            false,
            checkedPhases,
            cancellationToken);
        await TransmitPendingAsync(caller, cq, transmitted, cancellationToken);

        WebQsoStatus answer = await responder.WaitForSuggestionAsync(
            QsoSuggestionKind.AnswerCq,
            cancellationToken);
        await StopAndAssertAsync(
            "Awaiting call answer",
            caller,
            responder,
            QsoPhase.AwaitingCallAnswer,
            QsoPhase.AwaitingCallReplyConfirmation,
            0,
            0,
            false,
            checkedPhases,
            cancellationToken);
        await TransmitPendingAsync(responder, answer, transmitted, cancellationToken);

        WebQsoStatus callerExchange = await caller.WaitForSuggestionAsync(
            QsoSuggestionKind.SendExchange,
            cancellationToken);
        await StopAndAssertAsync(
            "Exchange prepared",
            caller,
            responder,
            QsoPhase.AwaitingExchangeConfirmation,
            QsoPhase.AwaitingExchange,
            0,
            0,
            false,
            checkedPhases,
            cancellationToken);
        await InterruptPendingTransmissionAsync(
            caller,
            responder,
            callerExchange,
            cancellationToken);
        await StopAndAssertAsync(
            "Exchange interrupted",
            caller,
            responder,
            QsoPhase.AwaitingExchangeConfirmation,
            QsoPhase.AwaitingExchange,
            0,
            0,
            false,
            checkedPhases,
            cancellationToken);
        await TransmitPendingAsync(
            caller,
            callerExchange,
            transmitted,
            cancellationToken);

        WebQsoStatus responderExchange = await responder.WaitForSuggestionAsync(
            QsoSuggestionKind.SendExchange,
            cancellationToken);
        await StopAndAssertAsync(
            "Awaiting return exchange",
            caller,
            responder,
            QsoPhase.AwaitingClosing,
            QsoPhase.AwaitingExchangeConfirmation,
            0,
            0,
            false,
            checkedPhases,
            cancellationToken);
        await TransmitPendingAsync(
            responder,
            responderExchange,
            transmitted,
            cancellationToken);

        WebQsoStatus callerClosing = await caller.WaitForSuggestionAsync(
            QsoSuggestionKind.CloseQso,
            cancellationToken);
        await StopAndAssertAsync(
            "Closing",
            caller,
            responder,
            QsoPhase.AwaitingClosingConfirmation,
            QsoPhase.AwaitingClosing,
            0,
            0,
            false,
            checkedPhases,
            cancellationToken);
        await InterruptPendingTransmissionAsync(
            caller,
            responder,
            callerClosing,
            cancellationToken);
        await StopAndAssertAsync(
            "Closing interrupted",
            caller,
            responder,
            QsoPhase.AwaitingClosingConfirmation,
            QsoPhase.AwaitingClosing,
            0,
            0,
            false,
            checkedPhases,
            cancellationToken);
        Assert.True(await TransmitPendingAsync(
            caller,
            callerClosing,
            transmitted,
            cancellationToken));

        WebQsoStatus responderClosing = await responder.WaitForSuggestionAsync(
            QsoSuggestionKind.CloseQso,
            cancellationToken);
        await StopAndAssertAsync(
            "One local close, mutual QSO incomplete",
            caller,
            responder,
            QsoPhase.Completed,
            QsoPhase.AwaitingClosingConfirmation,
            expectedCallerLogs: 1,
            expectedResponderLogs: 0,
            expectMutualCompletion: false,
            checkedPhases,
            cancellationToken);
        Assert.True(await TransmitPendingAsync(
            responder,
            responderClosing,
            transmitted,
            cancellationToken));

        await StopAndAssertAsync(
            "Completed",
            caller,
            responder,
            QsoPhase.Completed,
            QsoPhase.Completed,
            expectedCallerLogs: 1,
            expectedResponderLogs: 1,
            expectMutualCompletion: true,
            checkedPhases,
            cancellationToken);

        Assert.Equal(
            [
                "Listening",
                "Calling",
                "Calling interrupted",
                "Awaiting call answer",
                "Exchange prepared",
                "Exchange interrupted",
                "Awaiting return exchange",
                "Closing",
                "Closing interrupted",
                "One local close, mutual QSO incomplete",
                "Completed"
            ],
            checkedPhases);
    }

    private static async Task InterruptPendingTransmissionAsync(
        RunningWebStation transmitting,
        RunningWebStation receiving,
        WebQsoStatus pending,
        CancellationToken cancellationToken)
    {
        QsoPhase transmittingPhase = transmitting.Qso.GetStatus().Phase;
        QsoPhase receivingPhase = receiving.Qso.GetStatus().Phase;
        WebTransmitRequest request = CreateTransmitRequest(pending);
        Task<SendCwResponse> send = transmitting.Web.TransmitAsync(
            request,
            cancellationToken);
        await WaitUntilAsync(
            async () => (await transmitting.Agent.GetStatusAsync(cancellationToken))
                .Radio.IsTransmitting,
            TimeSpan.FromSeconds(5),
            cancellationToken);

        StopResponse[] stops = await Task.WhenAll(
            transmitting.Agent.StopAsync(cancellationToken),
            receiving.Agent.StopAsync(cancellationToken));
        Assert.All(stops, static stop => Assert.True(stop.Accepted));
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await send);

        Assert.Equal(transmittingPhase, transmitting.Qso.GetStatus().Phase);
        Assert.Equal(receivingPhase, receiving.Qso.GetStatus().Phase);
        AssertReceiving(await transmitting.Agent.GetStatusAsync(cancellationToken));
        AssertReceiving(await receiving.Agent.GetStatusAsync(cancellationToken));
    }

    private static async Task StopAndAssertAsync(
        string checkpoint,
        RunningWebStation caller,
        RunningWebStation responder,
        QsoPhase expectedCallerPhase,
        QsoPhase expectedResponderPhase,
        int expectedCallerLogs,
        int expectedResponderLogs,
        bool expectMutualCompletion,
        List<string> checkedPhases,
        CancellationToken cancellationToken)
    {
        Assert.Equal(expectedCallerPhase, caller.Qso.GetStatus().Phase);
        Assert.Equal(expectedResponderPhase, responder.Qso.GetStatus().Phase);
        AgentLogbookResponse callerBefore =
            await caller.Agent.GetLogbookAsync(cancellationToken: cancellationToken);
        AgentLogbookResponse responderBefore =
            await responder.Agent.GetLogbookAsync(cancellationToken: cancellationToken);
        Assert.Equal(expectedCallerLogs, callerBefore.TotalCount);
        Assert.Equal(expectedResponderLogs, responderBefore.TotalCount);

        StopResponse[] first = await Task.WhenAll(
            caller.Agent.StopAsync(cancellationToken),
            responder.Agent.StopAsync(cancellationToken));
        StopResponse[] repeated = await Task.WhenAll(
            caller.Agent.StopAsync(cancellationToken),
            responder.Agent.StopAsync(cancellationToken));
        Assert.All(first.Concat(repeated), static stop => Assert.True(stop.Accepted));

        AgentLogbookResponse callerAfter =
            await caller.Agent.GetLogbookAsync(cancellationToken: cancellationToken);
        AgentLogbookResponse responderAfter =
            await responder.Agent.GetLogbookAsync(cancellationToken: cancellationToken);
        Assert.Equal(expectedCallerPhase, caller.Qso.GetStatus().Phase);
        Assert.Equal(expectedResponderPhase, responder.Qso.GetStatus().Phase);
        Assert.Equal(callerBefore.Entries, callerAfter.Entries);
        Assert.Equal(responderBefore.Entries, responderAfter.Entries);
        Assert.InRange(callerAfter.TotalCount, 0, 1);
        Assert.InRange(responderAfter.TotalCount, 0, 1);
        Assert.Equal(expectMutualCompletion, IsMutuallyCompleted(caller, responder));
        AssertReceiving(await caller.Agent.GetStatusAsync(cancellationToken));
        AssertReceiving(await responder.Agent.GetStatusAsync(cancellationToken));
        checkedPhases.Add(checkpoint);
    }

    private static async Task<bool> TransmitPendingAsync(
        RunningWebStation station,
        WebQsoStatus status,
        List<(string Station, string Text)> transmitted,
        CancellationToken cancellationToken)
    {
        WebQsoSuggestion suggestion = Assert.IsType<WebQsoSuggestion>(status.Suggestion);
        WebTransmitRequest request = CreateTransmitRequest(status);
        SendCwResponse response = await station.Web.TransmitAsync(
            request,
            cancellationToken);

        Assert.True(response.Accepted);
        Assert.True(response.RadioStateRestored);
        transmitted.Add((station.StationId, suggestion.Text));

        WebCompletedQso? completed = station.Qso.ConfirmTransmitted(
            suggestion.Revision,
            suggestion.Text);
        if (completed is null)
        {
            return false;
        }

        await station.Web.AppendCompletedQsoAsync(
            completed,
            FrequencyHz,
            cancellationToken);
        return true;
    }

    private static WebTransmitRequest CreateTransmitRequest(WebQsoStatus status)
    {
        WebQsoSuggestion suggestion = Assert.IsType<WebQsoSuggestion>(status.Suggestion);
        return new WebTransmitRequest(
            suggestion.Text,
            WordsPerMinute,
            FrequencyHz,
            RfPowerLevel,
            Confirmed: true,
            QsoSuggestionRevision: suggestion.Revision);
    }

    private static void CaptureEvents(
        RunningWebStation caller,
        RunningWebStation responder,
        IDictionary<(string Station, long Sequence), ObservedStationEvent> observed)
    {
        Capture(caller, observed);
        Capture(responder, observed);
    }

    private static void Capture(
        RunningWebStation station,
        IDictionary<(string Station, long Sequence), ObservedStationEvent> observed)
    {
        foreach (WebTimelineEvent item in station.Events.GetSnapshot()
                     .Where(static item =>
                         item.Type is nameof(AgentEventType.CwTransmitStarted) or
                             nameof(AgentEventType.CwDecoded) or
                             nameof(AgentEventType.QsoLogged)))
        {
            observed[(station.StationId, item.Sequence)] = new ObservedStationEvent(
                station.StationId,
                item.Sequence,
                Enum.Parse<AgentEventType>(item.Type),
                item.DecodedText);
        }
    }

    private static void AssertActualTxRxEvents(
        IEnumerable<ObservedStationEvent> events,
        IReadOnlyCollection<(string Station, string Text)> transmitted)
    {
        ObservedStationEvent[] captured = events.ToArray();
        foreach (string stationId in new[] { "station-alpha", "station-bravo" })
        {
            ObservedStationEvent[] stationEvents = captured
                .Where(item => item.Station == stationId)
                .ToArray();
            Assert.Equal(
                3,
                stationEvents.Count(static item =>
                    item.Type == AgentEventType.CwTransmitStarted));
            Assert.Equal(
                3,
                stationEvents.Count(static item => item.Type == AgentEventType.CwDecoded));
            Assert.Single(
                stationEvents,
                static item => item.Type == AgentEventType.QsoLogged);

            string[] expectedReceived = transmitted
                .Where(item => item.Station != stationId)
                .Select(static item => item.Text)
                .Order(StringComparer.Ordinal)
                .ToArray();
            string[] actualReceived = stationEvents
                .Where(static item => item.Type == AgentEventType.CwDecoded)
                .Select(static item => Assert.IsType<string>(item.DecodedText))
                .Order(StringComparer.Ordinal)
                .ToArray();
            Assert.Equal(expectedReceived, actualReceived);
        }
    }

    private static void AssertMirroredLogs(
        AgentLogbookResponse callerLog,
        AgentLogbookResponse responderLog)
    {
        AgentLogbookEntry callerEntry = Assert.Single(callerLog.Entries);
        AgentLogbookEntry responderEntry = Assert.Single(responderLog.Entries);
        Assert.Equal("XX1BBB", callerEntry.Callsign);
        Assert.Equal("XX0AAA", responderEntry.Callsign);
        Assert.Equal(callerEntry.FrequencyMegahertz, responderEntry.FrequencyMegahertz);
        Assert.Equal(callerEntry.Mode, responderEntry.Mode);
        Assert.Equal(callerEntry.RstSent, responderEntry.RstReceived);
        Assert.Equal(callerEntry.RstReceived, responderEntry.RstSent);
    }

    private static void AssertReceiving(AgentStatusResponse status)
    {
        Assert.Equal(AgentDeviceConnectionState.Connected, status.Radio.ConnectionState);
        Assert.False(status.Radio.IsTransmitting);
        Assert.Equal(FrequencyHz, status.Radio.FrequencyHz);
        Assert.Equal(AgentRadioMode.Cw.ToString(), status.Radio.Mode);
        Assert.Equal(AgentActivity.Receiving, status.Activity);
        Assert.True(status.Audio.IsMonitoring);
    }

    private static bool IsMutuallyCompleted(
        RunningWebStation caller,
        RunningWebStation responder) =>
        caller.Qso.GetStatus().Phase == QsoPhase.Completed &&
        responder.Qso.GetStatus().Phase == QsoPhase.Completed;

    private static async Task WaitUntilAsync(
        Func<Task<bool>> condition,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await condition())
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken);
        }

        Assert.Fail($"Condition was not reached within {timeout}.");
    }

    private sealed class RunningEther : IAsyncDisposable
    {
        private readonly WebApplication _application;
        private readonly HttpClient _http;

        private RunningEther(WebApplication application, Uri address)
        {
            _application = application;
            Address = address;
            _http = new HttpClient { BaseAddress = address };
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

        public Task WaitForReceivingStationsAsync(
            IReadOnlyCollection<string> stationIds,
            CancellationToken cancellationToken) =>
            WaitUntilAsync(
                async () =>
                {
                    using JsonDocument document = JsonDocument.Parse(
                        await _http.GetStringAsync(
                            "/ether/v1/status",
                            cancellationToken));
                    HashSet<string> receiving = document.RootElement
                        .GetProperty("stations")
                        .EnumerateArray()
                        .Where(static item => item.GetProperty("isReceiving").GetBoolean())
                        .Select(static item => item.GetProperty("stationId").GetString()!)
                        .ToHashSet(StringComparer.Ordinal);
                    return stationIds.All(receiving.Contains);
                },
                TimeSpan.FromSeconds(8),
                cancellationToken);

        public async ValueTask DisposeAsync()
        {
            _http.Dispose();
            await _application.StopAsync();
            await _application.DisposeAsync();
        }
    }

    private sealed class RunningWebStation : IAsyncDisposable
    {
        private readonly WebApplication _application;
        private readonly HttpClient _commands;
        private readonly HttpClient _eventStream;
        private readonly string _dataRoot;

        private RunningWebStation(
            string stationId,
            string dataRoot,
            WebApplication application,
            HttpClient commands,
            HttpClient eventStream,
            AgentApiClient agent,
            WebOperatorSession web,
            WebEventBuffer events,
            WebQsoSession qso)
        {
            StationId = stationId;
            _dataRoot = dataRoot;
            _application = application;
            _commands = commands;
            _eventStream = eventStream;
            Agent = agent;
            Web = web;
            Events = events;
            Qso = qso;
        }

        public string StationId { get; }

        public AgentApiClient Agent { get; }

        public WebOperatorSession Web { get; }

        public WebEventBuffer Events { get; }

        public WebQsoSession Qso { get; }

        public static async Task<RunningWebStation> StartAsync(
            Uri etherUri,
            string stationId,
            string callsign,
            CancellationToken cancellationToken)
        {
            string dataRoot = Path.Combine(
                Path.GetTempPath(),
                "cwcopilot-acceptance",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dataRoot);
            WebApplication application = VirtualAgentHostApplication.Create(
                [],
                new VirtualAgentOptions(
                    new Uri("http://127.0.0.1:0"),
                    etherUri,
                    stationId,
                    dataRoot));
            await application.StartAsync(cancellationToken);

            HttpClient commands = new() { Timeout = TimeSpan.FromSeconds(75) };
            HttpClient eventStream = new() { Timeout = Timeout.InfiniteTimeSpan };
            AgentApiClient agent = new(
                commands,
                BoundAddress(application),
                clientInstance: $"acceptance-{stationId}",
                eventHttpClient: eventStream);
            OperatorLeaseResponse setupLease = await agent.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest($"setup-{stationId}", 30),
                cancellationToken);
            await agent.UpdateOperatorProfileAsync(
                setupLease.LeaseToken,
                new UpdateOperatorProfileRequest(callsign),
                cancellationToken);
            await agent.ReleaseLeaseAsync(setupLease.LeaseToken, cancellationToken);

            WebEventBuffer events = new(agent);
            WebQsoSession qso = new(agent, events);
            WebOperatorSession web = new(
                agent,
                NullLogger<WebOperatorSession>.Instance);
            await events.StartAsync(cancellationToken);
            await qso.StartAsync(cancellationToken);
            await web.StartAsync(cancellationToken);
            return new RunningWebStation(
                stationId,
                dataRoot,
                application,
                commands,
                eventStream,
                agent,
                web,
                events,
                qso);
        }

        public async Task StartReceiveAsync(CancellationToken cancellationToken)
        {
            await Web.AcquireAsync(cancellationToken);
            await Web.StartReceiveAsync(
                new WebReceiveRequest(
                    FrequencyHz,
                    AgentRadioMode.Cw,
                    SquelchLevel: 0),
                cancellationToken);
        }

        public async Task<WebQsoStatus> WaitForSuggestionAsync(
            QsoSuggestionKind kind,
            CancellationToken cancellationToken)
        {
            WebQsoStatus? result = null;
            await WaitUntilAsync(
                () =>
                {
                    WebQsoStatus current = Qso.GetStatus();
                    if (current.Suggestion?.Kind == kind)
                    {
                        result = current;
                        return Task.FromResult(true);
                    }

                    return Task.FromResult(false);
                },
                TimeSpan.FromSeconds(8),
                cancellationToken);
            return Assert.IsType<WebQsoStatus>(result);
        }

        public async ValueTask DisposeAsync()
        {
            using CancellationTokenSource shutdown = new(TimeSpan.FromSeconds(10));
            try
            {
                await Qso.StopAsync(shutdown.Token);
                await Events.StopAsync(shutdown.Token);
                await Web.StopAsync(shutdown.Token);
            }
            finally
            {
                Qso.Dispose();
                Events.Dispose();
                Web.Dispose();
                _commands.Dispose();
                _eventStream.Dispose();
                await _application.StopAsync(shutdown.Token);
                await _application.DisposeAsync();
                DeleteTemporaryDirectory(_dataRoot);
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

    private static void DeleteTemporaryDirectory(string path)
    {
        string allowedParent = Path.GetFullPath(
            Path.Combine(Path.GetTempPath(), "cwcopilot-acceptance"));
        string allowedPrefix = allowedParent.TrimEnd(
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(path);
        if (!fullPath.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "Acceptance-test cleanup path escapes its private temporary directory.");
        }

        if (Directory.Exists(fullPath))
        {
            Directory.Delete(fullPath, recursive: true);
        }
    }

    private sealed record ObservedStationEvent(
        string Station,
        long Sequence,
        AgentEventType Type,
        string? DecodedText);
}
