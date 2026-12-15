using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Domain.Qso;
using CWCopilot.Runtime.Ai;
using CWCopilot.Runtime.Qso;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class MainWindowViewModelTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServerPrepareCqKeepsPreviousDraftAndNeverTouchesRadio(bool draftBeforeHandshake)
    {
        string directory = Directory.CreateTempSubdirectory("cwcopilot-prepare-cq-").FullName;
        using PendingSessionDraftStore store = new(Path.Combine(directory, "draft.json"));
        try
        {
            FakeAgentClient client = new() { SessionEnabled = true, FailAudioStart = true };
            client.Session = client.Session with { Mode = AgentRunMode.SemiAutomatic };
            using MainWindowViewModel model = new(client, new InlineSynchronizationContext(), pendingSessionDraftStore: store);
            if (draftBeforeHandshake) model.TransmitText = "PREVIOUS LOCAL DRAFT";
            await model.InitializeAsync();
            await model.TakeControlAsync();
            if (!draftBeforeHandshake) model.TransmitText = "PREVIOUS LOCAL DRAFT";
            await model.GiveCqAsync();
            Assert.True(client.LastSessionUpdateRequest!.PrepareCq);
            Assert.Null(client.LastSessionUpdateRequest.DraftText);
            Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", model.TransmitText);
            Assert.Equal(model.TransmitText, client.Session.DraftText);
            Assert.Equal("PREVIOUS LOCAL DRAFT", model.SavedSessionDraftText);
            PendingSessionDraft retained = Assert.IsType<PendingSessionDraft>(model.SelectedSavedSessionDraft);
            Assert.Contains(await store.LoadForOwnerAsync(retained.StationProfileId, retained.OperatorCallsign),
                item => item.Text == "PREVIOUS LOCAL DRAFT");
            Assert.Equal(0, client.SendCalls);
            Assert.Equal(0, client.ConnectCalls);
            Assert.Equal(0, client.AudioStartCalls);
            Assert.Equal(0, client.ReceiveStartCalls);
            Assert.Null(client.Configuration);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task LegacyPrepareCqDoesNotRequireWorkingReceive()
    {
        FakeAgentClient client = new() { FailAudioStart = true };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext())
        { SelectedRunMode = AgentRunMode.SemiAutomatic };
        await model.InitializeAsync();
        await model.GiveCqAsync();
        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", model.TransmitText);
        Assert.Equal(0, client.SendCalls);
        Assert.Equal(0, client.ConnectCalls);
        Assert.Equal(0, client.AudioStartCalls);
        Assert.Equal(0, client.ReceiveStartCalls);
        Assert.Null(client.Configuration);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DraftTypedBeforeHandshakeSurvivesConnectionWithoutChangingStation(bool anotherOperator)
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        client.Session = client.Session with { DraftText = "SERVER REPLY" };
        if (anotherOperator) await client.AcquireLeaseAsync(new("another synthetic operator", 300));
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        model.TransmitText = "XX1TEST DE XX0TEST LOCAL BK";
        await model.InitializeAsync();
        Assert.Equal("XX1TEST DE XX0TEST LOCAL BK", model.TransmitText);
        Assert.Equal(model.TransmitText, model.SavedSessionDraftText);
        Assert.Equal("SERVER REPLY", client.Session.DraftText);
        Assert.False(model.HasControl);
        Assert.False(model.RestoreSavedSessionDraftCommand.CanExecute(null));
        Assert.Equal(0, client.SessionUpdateCalls);
        Assert.Equal(0, client.SendCalls);
        client.Session = client.Session with { Revision = 2, DraftText = "NEW OPERATOR REPLY" };
        model.ApplyStationSession(client.Session);
        Assert.Equal("XX1TEST DE XX0TEST LOCAL BK", model.TransmitText);
        model.DiscardSavedSessionDraftCommand.Execute(null);
        await WaitUntilAsync(() => !model.HasSavedSessionDraft);
        Assert.Equal("NEW OPERATOR REPLY", model.TransmitText);
        Assert.Equal(0, client.SessionUpdateCalls);
    }

    [Fact]
    public async Task OfflineDraftSurvivesCloseAndIsRestoredOnlyAfterExplicitOperatorAction()
    {
        string directory = Directory.CreateTempSubdirectory("cwcopilot-offline-draft-").FullName;
        using PendingSessionDraftStore store = new(Path.Combine(directory, "draft.json"));
        try
        {
            FakeAgentClient client = new() { SessionEnabled = true };
            client.Session = client.Session with { DraftText = "SERVER ORIGINAL" };
            using (MainWindowViewModel first = new(client, new InlineSynchronizationContext(), pendingSessionDraftStore: store))
            {
                first.TransmitText = "FIRST";
                first.TransmitText = "LATEST LOCAL TEXT";
                first.BeginClose();
                await first.PrepareForCloseAsync();
            }
            using MainWindowViewModel restored = new(client, new InlineSynchronizationContext(), pendingSessionDraftStore: store);
            await restored.LoadConnectionDraftAsync();
            Assert.False(restored.IsAgentOnline);
            Assert.Equal("LATEST LOCAL TEXT", restored.TransmitText);
            await restored.InitializeAsync();
            await restored.TakeControlAsync();
            Assert.Equal("SERVER ORIGINAL", client.Session.DraftText);
            Assert.Equal(0, client.SessionUpdateCalls);
            restored.RestoreSavedSessionDraftCommand.Execute(null);
            await WaitUntilAsync(() => client.Session.DraftText == "LATEST LOCAL TEXT");
            await WaitUntilAsync(() => !restored.HasSavedSessionDraft);
            Assert.Equal(1, client.SessionUpdateCalls);
            Assert.Equal(0, client.SendCalls);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task RestoringOfflineDraftDoesNotOverwriteConcurrentServerEdit()
    {
        string directory = Directory.CreateTempSubdirectory("cwcopilot-offline-conflict-").FullName;
        using PendingSessionDraftStore store = new(Path.Combine(directory, "draft.json"));
        try
        {
            FakeAgentClient client = new() { SessionEnabled = true };
            client.Session = client.Session with { DraftText = "ORIGINAL" };
            using MainWindowViewModel model = new(client, new InlineSynchronizationContext(), pendingSessionDraftStore: store);
            model.TransmitText = "MY OFFLINE TEXT";
            await model.InitializeAsync();
            await model.TakeControlAsync();
            model.RestoreSavedSessionDraftCommand.Execute(null);
            await WaitUntilAsync(() => model.SelectedSavedSessionDraft?.StationProfileId == client.Session.StationProfileId);
            client.Session = client.Session with { Revision = 2, DraftText = "CONCURRENT SERVER EDIT" };
            model.ApplyStationSession(client.Session);
            await WaitUntilAsync(() => model.StatusMessage == UiText.Get("ServerSessionDraftConflict"));
            Assert.Equal("CONCURRENT SERVER EDIT", client.Session.DraftText);
            Assert.Equal("MY OFFLINE TEXT", model.SavedSessionDraftText);
            Assert.Equal(0, client.SessionUpdateCalls);
            Assert.Equal(0, client.SendCalls);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task OpeningTrainingStationListensWithoutTakingControlOrChangingAnotherSession()
    {
        FakeAgentClient station = new() { SessionEnabled = true, IsTraining = true };
        using MainWindowViewModel model = new(station, new InlineSynchronizationContext());
        await model.InitializeAsync();
        station.Session = station.Session with { Revision = 2, Mode = AgentRunMode.QsoRobot, RunState = StationSessionRunState.Running };
        model.ApplyStationSession(station.Session);
        await model.OpenTrainingReceptionAsync(firstUse: true);
        Assert.Equal(0, station.SessionPauseCalls);
        Assert.Equal(0, station.ReceiveStartCalls);
        station.Session = station.Session with
        {
            Revision = 3,
            Mode = AgentRunMode.SemiAutomatic,
            RunState = StationSessionRunState.Idle,
            DraftText = "XX1TEST DE XX0TEST BK"
        };
        model.ApplyStationSession(station.Session);
        await model.OpenTrainingReceptionAsync(firstUse: true);
        Assert.Equal(station.Session.DraftText, model.TransmitText);
        Assert.Equal(0, station.ReceiveStartCalls);
        station.Session = station.Session with { Revision = 4, DraftText = "" };
        model.ApplyStationSession(station.Session);
        await model.OpenTrainingReceptionAsync(firstUse: true);
        Assert.Equal(1, station.ReceiveStartCalls);
        Assert.Equal(14_060_000, station.Configuration?.FrequencyHz);
        Assert.False(model.HasControl);
        Assert.Equal(0, station.SessionUpdateCalls);
        Assert.Equal(0, station.SendCalls);
    }

    [Fact]
    public async Task RestoringOlderDraftKeepsAnotherEditedDraftAndNeverTransmits()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-drafts-" + Guid.NewGuid().ToString("N"));
        using PendingSessionDraftStore store = new(Path.Combine(directory, "draft.json"));
        try
        {
            FakeAgentClient client = new() { SessionEnabled = true };
            client.Session = client.Session with { DraftText = "SERVER ANSWER" };
            PendingSessionDraft older = new(client.Session.StationProfileId, "XX0TEST", "FIRST COPY", Guid.NewGuid());
            await store.SaveAsync(older);
            using MainWindowViewModel model = new(client, new InlineSynchronizationContext(), pendingSessionDraftStore: store);
            await model.InitializeAsync();
            await model.TakeControlAsync();
            model.TransmitText = "SECOND COPY";
            model.RestoreSavedSessionDraftCommand.Execute(null);
            await WaitUntilAsync(() => client.Session.DraftText == "FIRST COPY");
            await WaitUntilAsync(() => model.SavedSessionDraftText == "SECOND COPY");
            IReadOnlyList<PendingSessionDraft> remaining = await store.LoadForOwnerAsync(older.StationProfileId, older.OperatorCallsign);
            Assert.Equal("SECOND COPY", Assert.Single(remaining).Text);
            Assert.NotEqual(older.DraftId, remaining[0].DraftId);
            model.DiscardSavedSessionDraftCommand.Execute(null);
            await WaitUntilAsync(() => !model.HasSavedSessionDraft);
            Assert.Empty(await store.LoadForOwnerAsync(older.StationProfileId, older.OperatorCallsign));
            Assert.Equal("FIRST COPY", client.Session.DraftText);
            Assert.Equal(0, client.SendCalls);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task SeparateEditorsPreserveLegacyAndConcurrentDraftsAcrossRestart()
    {
        string directory = Directory.CreateTempSubdirectory("cwcopilot-drafts-").FullName;
        string path = Path.Combine(directory, "draft.json");
        using PendingSessionDraftStore first = new(path);
        using PendingSessionDraftStore second = new(path);
        try
        {
            await File.WriteAllTextAsync(path, """[{"StationProfileId":"test","OperatorCallsign":"XX0TEST","Text":"OLD"}]""");
            PendingSessionDraft earlier = new("test", "XX0TEST", "SAME TEXT", Guid.NewGuid());
            PendingSessionDraft later = earlier with { DraftId = Guid.NewGuid() };
            await Task.WhenAll(first.SaveAsync(earlier), second.SaveAsync(later));
            await first.SaveAsync(earlier with { Text = "EDITED" });
            await second.RemoveAsync(earlier);
            await first.RemoveAsync(later);
            using PendingSessionDraftStore reopened = new(path);
            var kept = await reopened.LoadForOwnerAsync("test", "XX0TEST");
            Assert.Equal(2, kept.Count);
            Assert.Contains(kept, d => d.DraftId == Guid.Empty && d.Text == "OLD");
            Assert.Contains(earlier with { Text = "EDITED" }, kept);
            Assert.Empty(await reopened.LoadForOwnerAsync("test", "XX1TEST"));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task SavingRobotRulesDoesNotStartRobotAndStartPreservesSavedRules()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext(), confirmCqRobotArm: _ => true);
        await model.InitializeAsync();
        StationAutomationSettings baseline = model.CurrentPolicySettings;
        StationAutomationPolicyEditor edit = new(baseline)
        { ScheduleEnabled = true, TimeZoneId = "UTC", Priority = "xx2test  XX1TEST", Excluded = "XX3TEST", MaximumTransmissions = "7", AllBands = true };
        edit.Windows[0].End = "1:00";
        await model.SaveAutomationPolicyAsync(client.Session.StationProfileId, baseline, edit);
        Assert.Equal(0, client.SessionStartCalls);
        Assert.Equal(0, client.SendCalls);
        Assert.Equal(60, Assert.Single(client.Session.Automation!.Schedule!.Windows).EndMinute);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            model.SaveAutomationPolicyAsync(client.Session.StationProfileId, baseline, edit));
        model.SelectedRunMode = AgentRunMode.QsoRobot;
        model.FrequencyText = "14060000";
        await model.StartCqRobotAsync();
        Assert.Equal(1, client.SessionStartCalls);
        Assert.Equal(7, client.Session.Automation.MaximumTotalTransmissions);
        Assert.Equal("XX2TEST", client.Session.Automation.Correspondents!.PriorityCallsigns[0]);
        Assert.Equal(RepeatQsoScope.AnyBand, client.Session.Automation.Correspondents.RepeatScope);
        Assert.Equal("UTC", client.Session.Automation.Schedule!.TimeZoneId);
        Assert.False(model.CanEditAutomationPolicy);
    }

    [Fact]
    public async Task ClosingImmediatelyAfterEditingFlushesDraftBeforeReleasingControl()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        await model.TakeControlAsync();
        model.TransmitText = "XX1TEST DE XX0TEST EDITED BK";
        model.BeginClose();
        await model.PrepareForCloseAsync();
        Assert.Equal(model.TransmitText, client.Session.DraftText);
        Assert.Equal(1, client.SessionUpdateCalls);
        Assert.Equal(1, client.LeasesReleased);
        Assert.Equal(0, client.SendCalls);
    }

    [Fact]
    public async Task ConflictingDraftSurvivesCloseAndNeedsExplicitRestore()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-draft-" + Guid.NewGuid().ToString("N"));
        using PendingSessionDraftStore store = new(Path.Combine(directory, "draft.json"));
        try
        {
            FakeAgentClient client = new() { SessionEnabled = true };
            client.Session = client.Session with { DraftText = "ORIGINAL" };
            using (MainWindowViewModel first = new(client, new InlineSynchronizationContext(), pendingSessionDraftStore: store))
            {
                await first.InitializeAsync();
                await first.TakeControlAsync();
                first.TransmitText = "MY UNSAVED TEXT";
                client.Session = client.Session with { Revision = 2, DraftText = "NEW SERVER ANSWER" };
                first.BeginClose();
                await first.PrepareForCloseAsync();
            }
            using MainWindowViewModel restored = new(client, new InlineSynchronizationContext(), pendingSessionDraftStore: store);
            await restored.InitializeAsync();
            Assert.True(restored.HasSavedSessionDraft);
            Assert.Equal("MY UNSAVED TEXT", restored.SavedSessionDraftText);
            Assert.Equal("NEW SERVER ANSWER", restored.TransmitText);
            Assert.False(restored.RestoreSavedSessionDraftCommand.CanExecute(null));
            await restored.TakeControlAsync();
            restored.RestoreSavedSessionDraftCommand.Execute(null);
            Assert.Equal("MY UNSAVED TEXT", restored.TransmitText);
            await WaitUntilAsync(() => client.Session.DraftText == "MY UNSAVED TEXT");
            await WaitUntilAsync(() => !restored.HasSavedSessionDraft);
            Assert.Equal(0, client.SendCalls);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task RestartedServerCanExposeLowerRevisionAndRecoveryRequiresConfirmation()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        client.Session = client.Session with { Revision = 200, DraftText = "OLD REPLY" };
        bool confirm = false;
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext(),
            confirmSessionRecovery: () => confirm);
        await model.InitializeAsync();
        await model.TakeControlAsync();
        client.StartedAtUtc = client.StartedAtUtc.AddMinutes(1);
        await client.ReleaseLeaseAsync("synthetic-secret-token");
        client.Session = client.Session with
        {
            Revision = 0,
            RunState = StationSessionRunState.Faulted,
            ErrorCode = "session_file_invalid",
            DraftText = ""
        };
        await model.RefreshAsync();
        Assert.False(model.HasControl);
        Assert.True(model.HasStationSessionIssue);
        Assert.True(model.IsSessionRecoveryAvailable);
        model.RecoverStationSessionCommand.Execute(null);
        await Task.Delay(20);
        Assert.Equal(0, client.SessionRecoveryCalls);
        confirm = true;
        model.RecoverStationSessionCommand.Execute(null);
        await WaitUntilAsync(() => client.SessionRecoveryCalls == 1);
        Assert.False(model.HasStationSessionIssue);
        Assert.Equal(AgentRunMode.Manual, model.SelectedRunMode);
        Assert.Equal(0, client.SendCalls);
        Assert.Equal(0, client.SessionStartCalls);
    }

    [Fact]
    public async Task ServerSessionObserverSeesCanonicalHistoryAndIgnoresLegacyScreenCopy()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        client.Session = client.Session with
        {
            Revision = 3,
            Mode = AgentRunMode.QsoRobot,
            RunState = StationSessionRunState.Running,
            RemoteCallsign = "XX1TEST",
            Phase = QsoPhase.AwaitingExchange.ToString(),
            Stage = "awaiting_exchange",
            DraftText = "XX1TEST DE XX0TEST R UR RST 599 BK",
            History = [new(1, DateTimeOffset.UnixEpoch, true, "CQ DE XX1TEST K", true, 14_060_000)],
            Expectations = [new(true, "XX0TEST DE XX1TEST R UR RST [RST] BK")]
        };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        model.SetReadOnlyObserver(true);
        await model.InitializeAsync();
        Assert.True(model.SupportsStationSession);
        Assert.Equal("XX1TEST", model.QsoRemoteCallsign);
        Assert.Single(model.TrafficMessages);
        Assert.Contains(model.QsoTimelineRows, row => row.Text.Contains("[RST]", StringComparison.Ordinal));
        model.ObserveOperatorActivity(new("STALE SCREEN", "OLD", "OLD", "OLD", "XX9TEST", false, 20));
        Assert.Equal(client.Session.DraftText, model.TransmitText);
        Assert.False(model.CanChangeRunMode);
        Assert.False(model.CanEditTransmitSettings);
        model.BeginClose();
        await model.PrepareForCloseAsync();
        Assert.Equal(0, client.StopCalls);
        Assert.Equal(0, client.SendCalls);
        Assert.Equal(0, client.SessionPauseCalls);
    }

    [Fact]
    public async Task ServerSessionStartTransfersControlAndClientCloseDoesNotStopRobot()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        client.Session = client.Session with { Mode = AgentRunMode.QsoRobot };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext(), confirmCqRobotArm: _ => true);
        await model.InitializeAsync();
        await model.TakeControlAsync();
        model.FrequencyText = "14060000";
        await model.StartCqRobotAsync();
        Assert.Equal(1, client.SessionStartCalls);
        Assert.False(model.HasControl);
        Assert.Equal(0, client.SendCalls);
        Assert.Equal(0, client.AudioStartCalls);
        model.BeginClose();
        await model.PrepareForCloseAsync();
        Assert.Equal(0, client.StopCalls);
        Assert.Equal(0, client.LeasesReleased);
    }

    [Fact]
    public async Task ServerSessionModeHandoffPreservesQsoAndAllowsEditableReply()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        client.Session = client.Session with
        {
            Mode = AgentRunMode.QsoRobot,
            RunState = StationSessionRunState.Running,
            RemoteCallsign = "XX1TEST",
            Phase = QsoPhase.AwaitingExchangeConfirmation.ToString(),
            DraftText = "XX1TEST DE XX0TEST 599 BK"
        };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        model.SelectedRunMode = AgentRunMode.SemiAutomatic;
        await WaitUntilAsync(() => model.SelectedRunMode == AgentRunMode.SemiAutomatic);
        Assert.Equal(1, client.SessionPauseCalls);
        Assert.True(model.HasControl);
        Assert.Equal("XX1TEST", model.QsoRemoteCallsign);
        Assert.Equal("XX1TEST DE XX0TEST 599 BK", model.TransmitText);
        Assert.True(model.CanEditTransmitSettings);
        Assert.Equal(0, client.SendCalls);
    }

    [Fact]
    public async Task ServerSessionPollingDoesNotOverwriteEditedDraftAndRejectsOldSnapshots()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        client.Session = client.Session with { Revision = 5, DraftText = "ORIGINAL", Mode = AgentRunMode.SemiAutomatic };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        await model.TakeControlAsync();
        model.TransmitText = "EDITED";
        model.ApplyStationSession(client.Session with { Revision = 6, DraftText = "NEW SERVER REPLY", RemoteCallsign = "XX1TEST" });
        model.ApplyStationSession(client.Session with { Revision = 4, RemoteCallsign = "XX9TEST" });
        Assert.Equal("EDITED", model.TransmitText);
        Assert.Equal("XX1TEST", model.QsoRemoteCallsign);
        await Task.Delay(500);
        Assert.Equal("EDITED", model.TransmitText);
        Assert.Equal(UiText.Get("ServerSessionDraftConflict"), model.StatusMessage);
        Assert.Equal(0, client.SessionUpdateCalls);
    }

    [Fact]
    public async Task ResumedDisplayDoesNotConfirmInterruptedRepeatFromEarlierIdenticalCq()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        const string text = "CQ DE XX0TEST";
        DateTimeOffset start = DateTimeOffset.UtcNow;
        StationSessionExchange previous = new(1, start.AddMinutes(-1), false, text, true, 14_060_000);
        StationSessionExchange pending = new(2, start.AddMilliseconds(-200), false, text, false, 14_060_000);
        StationSessionSnapshot onAir = client.Session with
        {
            Revision = 2,
            TransmitStartedAtUtc = start,
            TransmitText = text,
            ServerTimeUtc = start.AddSeconds(1),
            History = [previous, pending]
        };
        model.ApplyStationSession(onAir);
        Assert.True(model.IsTransmitLiveActive);
        model.ApplyStationSession(onAir with
        {
            Revision = 3,
            RunState = StationSessionRunState.Faulted,
            Stage = "safe_rx_unconfirmed",
            ErrorCode = "safe_rx_unconfirmed"
        });
        Assert.False(model.IsTransmitLiveActive);
        Assert.Equal(UiText.Get("TXINTERRUPTEDRadioRestorationNotConfirmed"), model.TransmitLiveState);
        model.ApplyStationSession(onAir with
        {
            Revision = 4,
            TransmitStartedAtUtc = null,
            TransmitText = null,
            RunState = StationSessionRunState.Paused,
            Stage = "stopped"
        });
        Assert.Equal(UiText.Get("TXSTOPPEDCATConfirmedReturnToRX"), model.TransmitLiveState);
        model.ApplyStationSession(onAir with
        {
            Revision = 5,
            TransmitStartedAtUtc = start.AddMinutes(2),
            History = [previous, pending with { Sequence = 3 }]
        });
        model.ApplyStationSession(onAir with
        {
            Revision = 6,
            TransmitStartedAtUtc = null,
            TransmitText = null,
            History = [previous, pending with { Sequence = 3, Confirmed = true }]
        });
        Assert.Equal(UiText.Get("TXCOMPLETECATConfirmedReturnToRX"), model.TransmitLiveState);
    }

    [Fact]
    public async Task ServerSessionUsesServerClockForCountdownAndJoinsActiveTransmission()
    {
        FakeAgentClient client = new() { SessionEnabled = true };
        DateTimeOffset remoteNow = DateTimeOffset.UnixEpoch.AddDays(2);
        client.Session = client.Session with
        {
            Revision = 2,
            Mode = AgentRunMode.QsoRobot,
            RunState = StationSessionRunState.Running,
            Stage = "quiet_guard",
            ServerTimeUtc = remoteNow,
            DeadlineUtc = remoteNow.AddSeconds(30),
            StageStartedAtUtc = remoteNow.AddSeconds(-30),
            Automation = new(14_060_000, InitiateCq: true)
        };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        Assert.Equal(50, model.AutomationCurrentProgressPercent);
        model.ApplyStationSession(client.Session with
        {
            Revision = 3,
            Stage = "transmitting_cq",
            TransmitText = "CQ CQ DE XX0TEST XX0TEST K",
            TransmitStartedAtUtc = remoteNow.AddSeconds(-3)
        });
        Assert.True(model.IsTransmitLiveActive);
        Assert.True(model.TransmitProgressPercent > 0);
        model.ApplyStationSession(client.Session with { Revision = 4, Logged = true, RemoteCallsign = "XX1TEST" });
        Assert.True(model.IsQsoCompletionVisible);
        Assert.False(model.IsTransmitLiveActive);
        Assert.Equal(0, client.SendCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UncertainReceptionNeverAdvancesQsoOrBecomesConfirmedTraffic(bool legacyPayload)
    {
        FakeAgentClient client = new();
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext())
        {
            SelectedRunMode = AgentRunMode.SemiAutomatic,
            FrequencyText = "14060000"
        };
        await model.InitializeAsync();
        await model.GiveCqAsync();
        Assert.Equal(0, client.SendCalls);
        Assert.Equal(0, client.ConnectCalls);
        Assert.Equal(0, client.AudioStartCalls);
        await model.StartListeningAsync();
        Assert.Equal(0, client.SendCalls);
        await model.SendCwAsync();
        Assert.Equal(1, client.SendCalls);
        string phase = model.QsoPhaseText;
        string draft = model.TransmitText;
        int trafficCount = model.TrafficMessages.Count;
        client.PublishUncertain("XX0TEST DE XX1TEST K", legacyPayload);
        await WaitUntilAsync(() => model.ReceptionPreviewColor == "#FFC477");
        Assert.Equal(phase, model.QsoPhaseText);
        Assert.Equal(draft, model.TransmitText);
        Assert.Equal(trafficCount, model.TrafficMessages.Count);
        Assert.Equal(UiText.Get("LiveUncertainReception"), model.ReceptionSignalSummary);
        typeof(MainWindowViewModel).GetMethod("ApplyReceptionPreview", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(model, [new AgentCwReceptionFrame([], 700, true)]);
        Assert.Equal(UiText.Get("LiveUncertainReception"), model.ReceptionSignalSummary);
        Assert.Equal("#FFC477", model.ReceptionPreviewColor);
        Assert.Equal(trafficCount, model.TrafficMessages.Count);
        typeof(MainWindowViewModel).GetMethod("ApplyReceptionPreview", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(model, [new AgentCwReceptionFrame([new AgentCwReceptionSignal(700, "CQ CQ", "", 0.95, false, true, 20)], 700, true)]);
        Assert.Equal("#77E6D0", model.ReceptionPreviewColor);
        Assert.Equal(phase, model.QsoPhaseText);
        client.PublishDecoded("XX0TEST DE XX1TEST K");
        await WaitUntilAsync(() => model.QsoRemoteCallsign == "XX1TEST");
        Assert.True(model.TrafficMessages.Count > trafficCount);
    }

    [Fact]
    public async Task LeaseRenewalAndEmptyObserverPollPreserveOwnedQsoAndLiveTransmission()
    {
        using MainWindowViewModel vm = new(new FakeAgentClient(), new InlineSynchronizationContext());
        await vm.InitializeAsync();
        await vm.TakeControlAsync();
        vm.PrepareQsoFromTraffic(new(DateTimeOffset.UtcNow, OperatorTrafficDirection.Received, "CQ DE XX1TEST K"));
        vm.TransmitText = "XX1TEST DE XX0TEST XX0TEST K";
        string phase = vm.QsoPhaseText;
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.IsTransmitLiveActive))!
            .SetValue(vm, true);
        typeof(MainWindowViewModel).GetMethod("ApplyOwnedLease", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(vm, [new OperatorLeaseResponse("synthetic-renewed-lease", "Synthetic operator", DateTimeOffset.UtcNow.AddMinutes(2))]);
        vm.ClearObservedOperatorActivity();
        vm.ClearObservedOperatorActivity();
        Assert.True(vm.IsTransmitLiveActive);
        Assert.Equal(phase, vm.QsoPhaseText);
        Assert.Equal("XX1TEST", vm.QsoRemoteCallsign);
        Assert.Equal("XX1TEST DE XX0TEST XX0TEST K", vm.TransmitText);
    }

    [Fact]
    public async Task ReadOnlyProfileCannotAcquireControlOrMutateStationEvenWithRobotCredential()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel vm = new(client, new InlineSynchronizationContext());
        vm.SetReadOnlyObserver(true);
        await vm.InitializeAsync();
        Assert.False(vm.TakeControlCommand.CanExecute(null));
        Assert.False(vm.EmergencyStopCommand.CanExecute(null));
        Assert.False(vm.StartListeningCommand.CanExecute(null));
        await vm.TakeControlAsync();
        await vm.StartListeningAsync();
        await vm.EmergencyStopAsync();
        await vm.StartCqRobotAsync();
        await vm.StartAiRobotAsync();
        Assert.False(vm.HasControl);
        Assert.Equal(0, client.LeasesAcquired);
        Assert.Equal(0, client.StopCalls);
        Assert.Equal(0, client.AudioStartCalls);
        Assert.Equal(0, client.SendCalls);
    }

    [Fact]
    public async Task ObserverMirrorsOperatorPresentationWithoutStartingRobotOrLosingItsDraft()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel vm = new(client, new InlineSynchronizationContext());
        await vm.InitializeAsync();
        vm.SelectedRunMode = AgentRunMode.Manual;
        vm.TransmitText = "SYNTHETIC LOCAL DRAFT";
        OperatorActivity observed = new("XX1TEST DE XX0TEST 73", "Synthetic closing", "Synthetic explanation",
            "Synthetic next", "XX1TEST", true, 20, Presentation: new(
                AgentRunMode.QsoRobot, "Synthetic QSO title",
                [new("Synthetic expected RX", "XX0TEST DE XX1TEST 73 SK", "#72CBB0")],
                false, "", "", new("Synthetic TX", "Synthetic live", "XX1", "T", "EST", ".", "-", ".",
                    "2 / 4 s", 50),
                new("Synthetic current", "Current detail", "2 s", 50, "Synthetic next", "Next detail", "4 s",
                    "Following", "Following detail", "6 s"),
                [new(DateTimeOffset.UnixEpoch, true, "CQ DE XX1TEST K")]));
        vm.ObserveOperatorActivity(observed);

        Assert.Equal(AgentRunMode.QsoRobot, vm.SelectedRunMode);
        Assert.False(vm.CanChangeRunMode);
        Assert.False(vm.CanEditTransmitSettings);
        Assert.Equal(observed.DraftText, vm.TransmitText);
        Assert.Equal("Synthetic QSO title", vm.QsoTimelineTitle);
        Assert.Single(vm.QsoTimelineRows);
        Assert.Equal("XX0TEST DE XX1TEST 73 SK", vm.QsoTimelineRows[0].Text);
        Assert.True(vm.IsTransmitLiveActive);
        Assert.Equal(50, vm.TransmitProgressPercent);
        Assert.Equal("Synthetic next", vm.AutomationNextTitle);
        Assert.Single(vm.TrafficMessages);
        Assert.Equal("CQ DE XX1TEST K", vm.TrafficMessages[0].Text);
        Assert.Equal(0, client.SendCalls);
        Assert.Equal(0, client.LeasesAcquired);

        vm.ObserveOperatorActivity(observed with
        {
            IsTransmitting = false,
            Presentation = observed.Presentation! with
            {
                IsCompleted = true,
                CompletionTitle = "Synthetic completed",
                CompletionDetail = "Synthetic logged"
            }
        });
        Assert.True(vm.IsQsoCompletionVisible);
        Assert.Equal("Synthetic completed", vm.QsoCompletionTitle);
        Assert.False(vm.IsTransmitLiveActive);

        vm.ClearObservedOperatorActivity();
        Assert.Equal(AgentRunMode.Manual, vm.SelectedRunMode);
        Assert.Equal("SYNTHETIC LOCAL DRAFT", vm.TransmitText);
        Assert.False(vm.IsQsoCompletionVisible);
        Assert.False(vm.IsTransmitLiveActive);
        Assert.True(vm.CanChangeRunMode);
        Assert.Equal(0, client.SendCalls);
        typeof(MainWindowViewModel).GetMethod("ShowQsoCompletion", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(vm, ["XX2TEST", "Synthetic own completed QSO"]);
        vm.ObserveOperatorActivity(observed);
        Assert.False(vm.IsQsoCompletionVisible);
        vm.ClearObservedOperatorActivity();
        Assert.True(vm.IsQsoCompletionVisible);
        Assert.Equal("Synthetic own completed QSO", vm.QsoCompletionDetail);
    }

    [Fact]
    public async Task ObserverTimelineDistinguishesOfflineIdleAndActualReceive()
    {
        using MainWindowViewModel vm = new(new FakeAgentClient(), new InlineSynchronizationContext());
        vm.ShowPendingConnection(false, "Synthetic offline state");
        Assert.Equal(UiText.Get("StationDisconnected"), vm.ConnectionSummary);
        Assert.Equal(UiText.Get("QsoTimelineOfflineTitle"), vm.QsoTimelineTitle);

        await vm.InitializeAsync();
        Assert.Equal(UiText.Get("StationConnected"), vm.ConnectionSummary);
        Assert.Equal(UiText.Get("QsoTimelineIdleTitle"), vm.QsoTimelineTitle);
        Assert.Contains(vm.QsoTimelineRows, row => row.Text == UiText.Get("QsoReceiveOffObserver"));

        await vm.TakeControlAsync();
        Assert.Contains(vm.QsoTimelineRows, row => row.Text == UiText.Get("QsoReceiveOffOperator"));
        await vm.StartListeningAsync();
        Assert.Equal(UiText.Get("QsoTimelineListening"), vm.QsoTimelineTitle);
        Assert.DoesNotContain(vm.QsoTimelineRows, row => row.Text == UiText.Get("QsoReceiveOffOperator"));

        vm.ShowPendingConnection(false, "Synthetic connection loss");
        Assert.False(vm.IsListening);
        Assert.Null(vm.AudioVisualizationFrame);
        Assert.Equal(UiText.Get("QsoTimelineOfflineTitle"), vm.QsoTimelineTitle);
        Assert.Contains(vm.QsoTimelineRows, row => row.Text == UiText.Get("QsoDisconnectedDetail"));
        Assert.False(vm.SendCwCommand.CanExecute(null));
    }

    [Fact]
    public void IdleTransmitHintFollowsSelectedMode()
    {
        using MainWindowViewModel vm = new(new FakeAgentClient(), new InlineSynchronizationContext());
        vm.SelectedRunMode = AgentRunMode.QsoRobot;
        Assert.Equal(UiText.Get("RobotTxSessionConfirmation"), vm.TransmitState);
        vm.SelectedRunMode = AgentRunMode.AiRobot;
        Assert.Equal(UiText.Get("RobotTxSessionConfirmation"), vm.TransmitState);
        vm.SelectedRunMode = AgentRunMode.SemiAutomatic;
        Assert.Equal(UiText.Get("ManualSendHint"), vm.TransmitState);
    }

    [Fact]
    public async Task ManualDetourKeepsCorrespondentStageAndEditedReply()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel vm = new(client, new InlineSynchronizationContext());
        await vm.InitializeAsync();
        vm.PrepareQsoFromTraffic(new(DateTimeOffset.UtcNow, OperatorTrafficDirection.Received, "CQ DE XX1TEST K"));
        vm.TransmitText = "XX1TEST DE XX0TEST K";
        vm.SelectedRunMode = AgentRunMode.Manual;
        Assert.Equal("XX1TEST", vm.QsoRemoteCallsign);
        await vm.SendCwAsync();
        vm.SelectedRunMode = AgentRunMode.SemiAutomatic;
        Assert.Equal("Ожидание обмена", vm.QsoPhaseText);
        Assert.Equal("XX1TEST", vm.QsoRemoteCallsign);
        Assert.Contains(vm.QsoTimelineRows, row => row.Text == "XX1TEST DE XX0TEST K");
        Assert.False(vm.IsQsoCompletionVisible);
        Assert.Equal(1, client.SendCalls);
    }
    [Fact]
    public async Task DisposeDuringInitializationCancelsStartupBeforeEventWatch()
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            FakeAgentClient client = new() { PauseHealthCheck = true };
            MainWindowViewModel viewModel =
                new(client, new InlineSynchronizationContext());

            Task initialization = viewModel.InitializeAsync();
            await client.HealthCheckStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            viewModel.Dispose();
            await initialization.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, client.EventWatchStarts);
        }
    }

    [Fact]
    public async Task CloseDuringInitializationCompletesBeforeShutdownCleanup()
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            FakeAgentClient client = new() { PauseHealthCheck = true };
            using MainWindowViewModel viewModel =
                new(client, new InlineSynchronizationContext());

            Task initialization = viewModel.InitializeAsync();
            await client.HealthCheckStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            viewModel.BeginClose();
            await initialization.WaitAsync(TimeSpan.FromSeconds(5));
            await viewModel.PrepareForCloseAsync().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, client.EventWatchStarts);
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    public async Task NonRussianOperatorModesDoNotExposeRussianViewModelText(
        string cultureName)
    {
        CultureInfo previousUi = CultureInfo.CurrentUICulture;
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo culture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.CurrentCulture = culture;
            FakeAgentClient client = new();
            using MainWindowViewModel viewModel =
                new(client, new InlineSynchronizationContext());

            await viewModel.InitializeAsync();
            List<string> untranslated = [];
            foreach (AgentRunMode mode in Enum.GetValues<AgentRunMode>())
            {
                viewModel.SelectedRunMode = mode;
                foreach (PropertyInfo property in typeof(MainWindowViewModel)
                             .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                             .Where(static property =>
                                 property.PropertyType == typeof(string) &&
                                 property.GetIndexParameters().Length == 0))
                {
                    string? value = (string?)property.GetValue(viewModel);
                    if (!string.IsNullOrWhiteSpace(value) &&
                        Regex.IsMatch(value, "[А-Яа-яЁё]"))
                    {
                        untranslated.Add($"{mode}.{property.Name}: {value}");
                    }
                }
            }

            Assert.True(
                untranslated.Count == 0,
                "Untranslated operator text:" + Environment.NewLine +
                string.Join(Environment.NewLine, untranslated));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public async Task DesktopStartsAsObserverAndUsesOnePersistentLeaseAfterExplicitControl()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());

        await viewModel.InitializeAsync();

        Assert.False(viewModel.HasControl);
        Assert.Contains("управление свободно", viewModel.ControlState, StringComparison.Ordinal);
        Assert.True(viewModel.StartListeningCommand.CanExecute(null));
        Assert.True(viewModel.TakeControlCommand.CanExecute(null));

        await viewModel.TakeControlAsync();

        Assert.True(viewModel.HasControl);
        Assert.True(viewModel.StartListeningCommand.CanExecute(null));
        Assert.Equal(1, client.LeasesAcquired);
        Assert.Equal(0, client.LeasesReleased);

        await viewModel.StartListeningAsync();

        Assert.True(viewModel.IsListening);
        Assert.Equal(1, client.LeasesAcquired);
        Assert.Equal(0, client.LeasesReleased);

        await viewModel.ReleaseControlAsync();

        Assert.False(viewModel.HasControl);
        Assert.Equal(1, client.LeasesReleased);

        await viewModel.PrepareForCloseAsync();

        Assert.Equal(0, client.StopCalls);
    }

    [Fact]
    public async Task ViewerCredentialKeepsDesktopReadOnlyButLeavesStopAvailable()
    {
        FakeAgentClient client = new() { AccessRole = "Viewer" };
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());

        await viewModel.InitializeAsync();

        Assert.False(viewModel.TakeControlCommand.CanExecute(null));
        Assert.True(viewModel.EmergencyStopCommand.CanExecute(null));
        Assert.Contains(UiText.Get("AgentRoleViewer"), viewModel.AgentState, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ObserverRequestsAndClaimsExplicitControlHandoff()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new() { AutoApproveHandoffClaim = true };
        client.SetObservedLease("Synthetic Owner");
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());

        await viewModel.InitializeAsync();
        await viewModel.TakeControlAsync();
        await WaitUntilAsync(() => viewModel.HasControl);

        Assert.Equal(1, client.HandoffsRequested);
        Assert.True(viewModel.HasControl);
        Assert.Equal(UiText.Get("ControlTransferredToThisDesktop"), viewModel.StatusMessage);
        Assert.Contains("УПРАВЛЕНИЕ", viewModel.ControlState, StringComparison.Ordinal);
        Assert.Equal(0, client.LeasesAcquired);
    }

    [Fact]
    public async Task PendingHandoffDoesNotReportThatControlWasAcquired()
    {
        FakeAgentClient client = new();
        client.SetObservedLease("Synthetic Owner");
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        await model.TakeControlAsync();

        Assert.False(model.HasControl);
        Assert.False(model.TakeControlCommand.CanExecute(null));
        Assert.Equal(UiText.Format("HandoffWaitingForOwner", "Synthetic Owner"), model.StatusMessage);
        Assert.Equal(UiText.Get("HandoffWaiting"), model.ControlButtonText);
        Assert.Equal(UiText.Format("ControlHandoffAwaitingReply", "Synthetic Owner"), model.ControlState);
        Assert.Equal(1, client.HandoffsRequested);
    }

    [Fact]
    public async Task CurrentOwnerMustExplicitlyApproveHandoff()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext(),
            confirmControlHandoff: _ => true);
        await viewModel.InitializeAsync();
        await viewModel.TakeControlAsync();
        client.SetPendingHandoff("Synthetic Requester");

        client.PublishHandoffRequested();
        await WaitUntilAsync(() => client.HandoffsApproved == 1);
        await WaitUntilAsync(() => viewModel.Timeline.Any(
            item => item.Contains(UiText.Get("AgentConfirmedSTOPRestore"), StringComparison.Ordinal)));

        Assert.False(viewModel.HasControl);
        Assert.Equal(1, client.HandoffsApproved);
        Assert.Equal(0, client.HandoffsDenied);
        Assert.Contains(
            viewModel.Timeline,
            item => item.Contains(UiText.Get("AgentConfirmedSTOPRestore"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task StartsReceivePipelineWithoutTakingOperatorControl()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext())
        {
            FrequencyText = "144550000",
            SelectedMode = AgentRadioMode.Fm,
            SquelchText = "0"
        };

        await viewModel.InitializeAsync();
        await viewModel.StartListeningAsync();

        Assert.True(viewModel.IsListening);
        Assert.Equal(144_550_000, client.Configuration?.FrequencyHz);
        Assert.Equal(AgentRadioMode.Fm, client.Configuration?.Mode);
        Assert.Equal(1, client.ReceiveStartCalls);
        Assert.Equal(0, client.LeasesAcquired);
        Assert.Equal(0, client.LeasesReleased);
        Assert.DoesNotContain("synthetic-secret-token", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ApplyingNewFrequencyWhileReceivingRestartsAudioDecoder()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext())
        {
            FrequencyText = "144550000",
            SelectedMode = AgentRadioMode.Fm
        };

        await viewModel.InitializeAsync();
        Assert.Equal("Начать приём", viewModel.StartListeningButtonText);
        await viewModel.StartListeningAsync();
        Assert.Equal("Применить и продолжить приём", viewModel.StartListeningButtonText);

        viewModel.FrequencyText = "144600000";
        viewModel.SelectedMode = AgentRadioMode.Cw;
        await viewModel.StartListeningAsync();

        Assert.True(viewModel.IsListening);
        Assert.Equal(144_600_000, client.Configuration?.FrequencyHz);
        Assert.Equal(AgentRadioMode.Cw, client.Configuration?.Mode);
        Assert.Equal(2, client.AudioStartCalls);
        Assert.Equal(1, client.AudioStopCalls);
        Assert.Contains(
            viewModel.Timeline,
            item => item.Contains("аудиодекодер перезапущен", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AddsStructuredDecodedEventToReceivePane()
    {
        FakeAgentClient client = new() { PublishDecodedEvent = true };
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());

        await viewModel.InitializeAsync();
        await WaitUntilAsync(() => viewModel.DecodedMessages.Count > 0);

        Assert.Contains("XX0TEST", viewModel.DecodedMessages[0], StringComparison.Ordinal);
        Assert.Contains("700 Hz", viewModel.DecodedMessages[0], StringComparison.Ordinal);
        OperatorTrafficItem traffic = Assert.Single(viewModel.TrafficMessages);
        Assert.Equal(OperatorTrafficDirection.Received, traffic.Direction);
        Assert.Equal("XX0TEST", traffic.Text);
        Assert.Contains("700 Hz", traffic.Details, StringComparison.Ordinal);
        Assert.Equal(14_063_000, traffic.FrequencyHz);
        Assert.Contains("14", traffic.MetadataText, StringComparison.Ordinal);
        Assert.Contains("MHz", traffic.MetadataText, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(WorkedBeforeDecision.WorkedThisBandWithinWindow)]
    [InlineData(WorkedBeforeDecision.ReservedByAnotherSession)]
    [InlineData(WorkedBeforeDecision.WorkedOtherBandWithinWindow)]
    public async Task ReceivedTrafficShowsLocalizedAuthoritativeWorkedReason(
        WorkedBeforeDecision decision)
    {
        DateTimeOffset workedAt =
            new(2026, 7, 25, 18, 30, 0, TimeSpan.Zero);
        FakeAgentClient client = new()
        {
            PublishDecodedEvent = true,
            DecodedText = "CQ DE XX1TEST K",
            WorkedBeforeResult = new WorkedBeforeResponse(
                decision,
                "XX1TEST",
                "20 m",
                AutomaticReplyAllowed:
                    decision == WorkedBeforeDecision.WorkedOtherBandWithinWindow,
                LastWorkedAtUtc:
                    decision == WorkedBeforeDecision.WorkedThisBandWithinWindow
                        ? workedAt
                        : null,
                OtherBandName:
                    decision == WorkedBeforeDecision.WorkedOtherBandWithinWindow
                        ? "40 m"
                        : null)
        };
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext());

        await viewModel.InitializeAsync();
        await WaitUntilAsync(() =>
            viewModel.TrafficMessages.SingleOrDefault()?.HasWorkedBeforeReason == true);

        OperatorTrafficItem traffic = Assert.Single(viewModel.TrafficMessages);
        Assert.Contains("20 m", traffic.WorkedBeforeReason, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(traffic.WorkedBeforeText));
        if (decision == WorkedBeforeDecision.WorkedThisBandWithinWindow)
        {
            Assert.Equal(
                UiText.Format(
                    "WorkedBeforeReasonAt",
                    "XX1TEST",
                    "20 m",
                    workedAt.ToLocalTime()),
                traffic.WorkedBeforeReason);
            Assert.True(traffic.IsWorkedBefore);
        }
        else if (decision == WorkedBeforeDecision.WorkedOtherBandWithinWindow)
        {
            Assert.Contains("40 m", traffic.WorkedBeforeReason, StringComparison.Ordinal);
            Assert.Equal(UiText.Get("WorkedBeforeOtherBandBadge"), traffic.WorkedBeforeText);
            Assert.False(traffic.IsWorkedBefore);
        }
        else
        {
            Assert.Equal(UiText.Get("WorkedBeforeReservedBadge"), traffic.WorkedBeforeText);
            Assert.True(traffic.IsWorkedBefore);
        }
    }

    [Theory]
    [InlineData("phase_retry_exhausted|AwaitingExchange", "не получен адресованный обмен")]
    [InlineData(
        "phase_retry_exhausted|AwaitingClosing",
        "не получено адресованное подтверждение завершения QSO")]
    public void CqRobotCooldownDisplaysLocalizedFailureReason(
        string detail,
        string expected)
    {
        using RussianTextScope language = new();
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext())
        {
            SelectedRunMode = AgentRunMode.QsoRobot
        };

        viewModel.ApplyCqRobotProgress(
            new QsoRobotAgentProgress(
                "cooldown",
                CqCallsSent: 0,
                MaximumCqCalls: 3,
                DeadlineUtc: DateTimeOffset.UtcNow.AddSeconds(20),
                CqCycleNumber: 1,
                TotalTransmissions: 3,
                Detail: detail));

        Assert.Contains(expected, viewModel.AutomationCurrentDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("phase_retry", viewModel.AutomationCurrentDetail, StringComparison.Ordinal);
        Assert.DoesNotContain("Awaiting", viewModel.AutomationCurrentDetail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OperatorTimelineHidesAudioLevelAndLeaseHeartbeatNoise()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());

        await viewModel.InitializeAsync();
        client.PublishEvent(
            AgentEventType.OperatorLeaseRenewed,
            "Управляющая аренда продлена.");
        client.PublishEvent(
            AgentEventType.StatusChanged,
            "Уровень USB-аудиовхода обновлён.");
        client.PublishEvent(AgentEventType.StatusChanged, "USB audio input level updated.");
        client.PublishEvent(AgentEventType.Warning, "Synthetic operator warning.");
        await WaitUntilAsync(() => viewModel.Timeline.Any(
            item => item.Contains(UiText.Get("EventWarning"), StringComparison.Ordinal)));

        Assert.DoesNotContain(viewModel.Timeline, item =>
            item.Contains("аренда продлена", StringComparison.Ordinal));
        Assert.DoesNotContain(viewModel.Timeline, item =>
            item.Contains("аудиовхода обновлён", StringComparison.Ordinal));
        Assert.DoesNotContain(viewModel.Timeline, item =>
            item.Contains("USB audio input level updated", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReceiveStartFailureDoesNotAcquireControlOrClaimListening()
    {
        FakeAgentClient client = new() { FailAudioStart = true };
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());

        await viewModel.InitializeAsync();
        await viewModel.StartListeningAsync();

        Assert.Equal(1, client.ReceiveStartCalls);
        Assert.Equal(0, client.StopCalls);
        Assert.Equal(0, client.LeasesReleased);
        Assert.False(viewModel.IsListening);
        Assert.Contains(viewModel.Timeline, item =>
            item.Contains(UiText.Get("AudioReconnectFailed"), StringComparison.Ordinal));
    }

    [Fact]
    public async Task InvalidLocalInputDoesNotMarkHealthyAgentOffline()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext())
        {
            FrequencyText = "not-a-frequency"
        };

        await viewModel.InitializeAsync();
        await viewModel.StartListeningAsync();

        Assert.True(viewModel.IsAgentOnline);
        Assert.Contains("Частота", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(0, client.LeasesAcquired);
    }

    [Fact]
    public async Task ClosingAfterSharedReceiveLeavesStationReceiveRunning()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());

        await viewModel.InitializeAsync();
        await viewModel.StartListeningAsync();
        await viewModel.PrepareForCloseAsync();

        Assert.Equal(0, client.StopCalls);
        Assert.True(viewModel.IsListening);
    }

    [Fact]
    public async Task TimelineKeepsNewestOperatorEventAtTheTop()
    {
        using RussianTextScope language = new();
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());

        await viewModel.InitializeAsync();
        await viewModel.EmergencyStopAsync();

        Assert.Contains("STOP принят", viewModel.Timeline[0], StringComparison.Ordinal);
    }

    [Fact]
    public void SelectsCwSegmentWithoutSendingAnythingToAgent()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());

        BandSelectionItem band = Assert.Single(
            viewModel.AvailableBands,
            item => item.Name == "20 m");
        viewModel.SelectedBand = band;

        Assert.Equal("14060000", viewModel.FrequencyText);
        Assert.Equal(AgentRadioMode.Cw, viewModel.SelectedMode);
        Assert.Contains("14.000", viewModel.BandHint, StringComparison.Ordinal);
        Assert.Equal(0, client.LeasesAcquired);
    }

    [Fact]
    public void PowerSliderExplainsFullScaleAndSafeLimitSeparately()
    {
        using RussianTextScope language = new();
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());

        Assert.Contains("5% полной шкалы", viewModel.TransmitPowerDisplay,
            StringComparison.Ordinal);
        Assert.Contains("10%", viewModel.TransmitPowerLimitDisplay,
            StringComparison.Ordinal);
        Assert.Equal(25, viewModel.TransmitPowerAllowedScaleWidth.Value);
        Assert.Equal(230, viewModel.TransmitPowerUnavailableScaleWidth.Value);

        viewModel.TransmitPowerSliderValue = 200;

        Assert.Equal("25", viewModel.TransmitPowerText);
        Assert.Equal(25, viewModel.TransmitPowerSliderValue);

        viewModel.SelectedRunMode = AgentRunMode.QsoRobot;

        Assert.Equal(25, viewModel.MaximumTransmitPowerLevel);
        Assert.Equal("25", viewModel.TransmitPowerText);
        Assert.Equal(25, viewModel.EffectiveTransmitPowerLevel);
        Assert.DoesNotContain("ограничено", viewModel.TransmitPowerDisplay,
            StringComparison.Ordinal);
        Assert.Contains("10%", viewModel.TransmitPowerLimitDisplay,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task PowerSliderUsesSelectedStationBandLimitFromAgent()
    {
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());
        await viewModel.InitializeAsync();

        viewModel.SelectedBand = Assert.Single(
            viewModel.AvailableBands,
            item => item.Name == "20 m");
        viewModel.TransmitPowerSliderValue = 200;

        Assert.Equal(128, viewModel.MaximumTransmitPowerLevel);
        Assert.Equal("128", viewModel.TransmitPowerText);
        Assert.Contains("50%", viewModel.TransmitPowerLimitDisplay,
            StringComparison.Ordinal);

        viewModel.SelectedRunMode = AgentRunMode.QsoRobot;

        Assert.Equal(128, viewModel.MaximumTransmitPowerLevel);
        Assert.Equal("128", viewModel.TransmitPowerText);
        Assert.Equal(128, viewModel.EffectiveTransmitPowerLevel);
    }

    [Fact]
    public void AutomaticModesUseTheSamePreferredCwSpeed()
    {
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext())
        {
            TransmitWpmText = "48"
        };

        Assert.Equal(48, viewModel.EffectiveTransmitWpm);

        viewModel.SelectedRunMode = AgentRunMode.QsoRobot;
        Assert.Equal(48, viewModel.EffectiveTransmitWpm);

        viewModel.SelectedRunMode = AgentRunMode.AiRobot;
        Assert.Equal(48, viewModel.EffectiveTransmitWpm);
    }

    [Fact]
    public async Task RestoresStationBandPreferencesAndGlobalCwStyleSeparately()
    {
        using RussianTextScope language = new();
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-operating-preferences-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "operating-test.json");
        string cwStylePath = Path.Combine(directory, "cw-style.json");
        using DesktopOperatingPreferencesStore store = new(path);
        using DesktopCwStylePreferencesStore cwStyleStore = new(cwStylePath);
        try
        {
            using (MainWindowViewModel first = new(
                new FakeAgentClient(),
                new InlineSynchronizationContext(),
                operatingPreferencesStore: store,
                cwStylePreferencesStore: cwStyleStore))
            {
                await first.InitializeAsync();
                Assert.Equal("144050000", first.FrequencyText);
                Assert.Equal(AgentRadioMode.Cw, first.SelectedMode);

                first.SelectedBand = Assert.Single(
                    first.AvailableBands,
                    item => item.Name == "20 m");
                first.FrequencyText = "14063000";
                first.SelectedMode = AgentRadioMode.CwReverse;
                first.TransmitPowerText = "128";
                first.SelectedBand = Assert.Single(
                    first.AvailableBands,
                    item => item.Name == "2 m");
                await first.PrepareForCloseAsync();
            }

            await cwStyleStore.SaveAsync(new DesktopCwStylePreferences(23, true));

            using MainWindowViewModel restored = new(
                new FakeAgentClient(),
                new InlineSynchronizationContext(),
                operatingPreferencesStore: store,
                cwStylePreferencesStore: cwStyleStore);
            await restored.InitializeAsync();

            Assert.Equal("2 m", restored.SelectedBand?.Name);
            Assert.Equal("23", restored.TransmitWpmText);
            Assert.True(restored.UseHumanizedCwTiming);
            Assert.Contains("Живая рука", restored.CwTimingStyleDisplay,
                StringComparison.Ordinal);
            restored.SelectedBand = Assert.Single(
                restored.AvailableBands,
                item => item.Name == "20 m");
            Assert.Equal("14063000", restored.FrequencyText);
            Assert.Equal(AgentRadioMode.CwReverse, restored.SelectedMode);
            Assert.Equal("128", restored.TransmitPowerText);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void IdleTransmitVisualizationKeepsDraftVisibleWithoutTxState()
    {
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext())
        {
            TransmitText = "CQ DE XX0TEST",
            TransmitWpmText = "20"
        };

        Assert.False(viewModel.IsTransmitLiveActive);
        Assert.Equal("CQ DE XX0TEST", viewModel.TransmitTextPending);
        Assert.NotEqual("—", viewModel.TransmitMorsePending);
        Assert.Equal(0, viewModel.TransmitProgressPercent);
        Assert.Contains("RX", viewModel.TransmitLiveState, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StationFollowsRemoteTuneButPreservesLocalDraftAndRejectsLateStatus()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        await model.StartListeningAsync();
        Assert.Equal("2 m", model.SelectedBand?.Name);
        client.SetStationFrequency(24_906_000, 3);
        client.PublishEvent(AgentEventType.StatusChanged, "Synthetic remote tune");
        await WaitUntilAsync(() => model.FrequencyText == "24906000");
        Assert.Equal("12 m", model.SelectedBand?.Name);
        Assert.Contains("12 m", model.RadioState, StringComparison.Ordinal);
        Assert.Contains("CAT", model.RadioState, StringComparison.Ordinal);
        Assert.False(model.HasPendingTuning);
        Assert.Equal(1, client.ReceiveStartCalls);

        client.SetStationFrequency(144_050_000, 2);
        await model.RefreshAsync();
        Assert.Equal("12 m", model.SelectedBand?.Name);
        Assert.Equal(24_906_000, model.ConfirmedRadioFrequencyHz);

        model.SelectedBand = model.AvailableBands.Single(band => band.Name == "20 m");
        model.FrequencyText = "14061000";
        Assert.True(model.HasPendingTuning);
        Assert.Equal(24_906_000, model.ConfirmedRadioFrequencyHz);
        client.SetStationFrequency(7_030_000, 4);
        await model.RefreshAsync();
        Assert.Equal(7_030_000, model.ConfirmedRadioFrequencyHz);
        Assert.Equal("14061000", model.FrequencyText);
        Assert.Equal("20 m", model.SelectedBand?.Name);
        Assert.True(model.HasPendingTuning);
        model.FollowStationTuning();
        Assert.Equal("40 m", model.SelectedBand?.Name);
        Assert.Equal("7030000", model.FrequencyText);
        Assert.False(model.HasPendingTuning);
        Assert.Equal(1, client.ReceiveStartCalls);
    }

    [Fact]
    public async Task SelectingBandOnlyChangesDraftUntilStationConfirms()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        await model.StartListeningAsync();
        model.SelectedBand = model.AvailableBands.Single(band => band.Name == "12 m");
        Assert.True(model.HasPendingTuning);
        Assert.Contains("2 m", model.RadioState, StringComparison.Ordinal);
        Assert.Equal(144_050_000, model.ConfirmedRadioFrequencyHz);
        Assert.Equal(1, client.ReceiveStartCalls);
        await model.StartListeningAsync();
        Assert.Equal(24_906_000, model.ConfirmedRadioFrequencyHz);
        Assert.False(model.HasPendingTuning);
        Assert.Equal(2, client.ReceiveStartCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ObserverSeesOwnerAndCanRequestControlInsteadOfSilentlyRetuning(bool listening)
    {
        FakeAgentClient client = new();
        if (listening) await client.StartReceiveAsync(new(24_906_000, AgentRadioMode.Cw));
        client.SetObservedLease("Synthetic Owner");
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        Assert.Equal(!listening, model.ShowReceiveBlock);
        Assert.Equal(listening, model.IsListening);
        Assert.Contains("Synthetic Owner", model.StationReadinessSummary, StringComparison.Ordinal);
        Assert.Equal(UiText.Get("RequestControl"), model.ControlButtonText);
        Assert.False(model.StartListeningCommand.CanExecute(null));
        Assert.True(model.TakeControlCommand.CanExecute(null));
        Assert.True(model.EmergencyStopCommand.CanExecute(null));
        await model.StartListeningAsync();
        Assert.Equal(listening ? 1 : 0, client.ReceiveStartCalls);
        Assert.Contains("Synthetic Owner", model.StatusMessage, StringComparison.Ordinal);
        client.ClearObservedLease();
        client.PublishEvent(AgentEventType.OperatorLeaseReleased, "Synthetic release");
        await WaitUntilAsync(() => model.StartListeningCommand.CanExecute(null));
        Assert.False(model.ShowReceiveBlock);
        Assert.Equal(UiText.Get("TakeControl"), model.ControlButtonText);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeaseRacingWithStartDoesNotReportSuccessfulRetune(bool listening)
    {
        FakeAgentClient client = new();
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        if (listening) await model.StartListeningAsync();
        model.SelectedBand = model.AvailableBands.Single(band => band.Name == "12 m");
        client.SetObservedLease("Synthetic Owner");
        await model.StartListeningAsync();
        Assert.Equal(!listening, model.ShowReceiveBlock);
        Assert.Contains("Synthetic Owner", model.StatusMessage, StringComparison.Ordinal);
        Assert.NotEqual(24_906_000, model.ConfirmedRadioFrequencyHz);
        Assert.DoesNotContain(UiText.Get("FrequencyAndModeAppliedAudioDecoderRestarted"), model.Timeline);
    }

    [Fact]
    public async Task UnappliedFrequencyDraftDoesNotReplaceConfirmedRadioState()
    {
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());
        await viewModel.InitializeAsync();
        await viewModel.StartListeningAsync();
        long? confirmedFrequency = viewModel.ConfirmedRadioFrequencyHz;
        string confirmed = viewModel.RadioState;

        viewModel.FrequencyText = "7030000";
        viewModel.SelectedMode = AgentRadioMode.CwReverse;

        Assert.NotNull(confirmedFrequency);
        Assert.Equal(confirmedFrequency, viewModel.ConfirmedRadioFrequencyHz);
        Assert.Equal(confirmed, viewModel.RadioState);
        Assert.DoesNotContain("7.030", viewModel.RadioState, StringComparison.Ordinal);
        Assert.Equal("7030000", viewModel.FrequencyText);
        Assert.Equal(AgentRadioMode.CwReverse, viewModel.SelectedMode);
    }

    [Fact]
    public async Task SettingsWindowLoadsAndSavesSyntheticOperatorThroughLease()
    {
        FakeAgentClient client = new();
        using SettingsWindowViewModel viewModel = new(client);

        await viewModel.LoadAsync();
        viewModel.Callsign = "XX1TEST";
        viewModel.Qth = "SAMPLE HILL";
        Assert.True(viewModel.SaveCommand.CanExecute(null));
        Assert.True(Assert.Single(viewModel.TransmitBands, item => item.Name == "20 m").IsSelected);
        TransmitBandSelectionItem twoMeters = Assert.Single(
            viewModel.TransmitBands,
            item => item.Name == "2 m");
        twoMeters.IsSelected = true;
        twoMeters.MaximumPowerPercent = 50;
        await viewModel.SaveAsync();

        Assert.Equal("XX1TEST", client.LastOperatorRequest?.Callsign);
        Assert.Equal("SAMPLE HILL", client.LastOperatorRequest?.Qth);
        Assert.Contains("2 m", client.LastTransmitBandsRequest?.BandNames ?? []);
        AgentTransmitBandPowerLimit twoMeterLimit = Assert.Single(
            client.LastTransmitBandsRequest?.PowerLimits ?? [],
            limit => limit.BandName == "2 m");
        Assert.InRange(twoMeterLimit.MaximumRfPowerLevel, 127, 128);
        Assert.Equal(1, client.LeasesAcquired);
        Assert.Equal(1, client.LeasesReleased);
        Assert.Contains("COM999", viewModel.HardwareSummary, StringComparison.Ordinal);
        Assert.Contains(
            viewModel.DiagnosticFiles,
            item => item.Contains("cwcopilot-agent-synthetic.log", StringComparison.Ordinal));
        Assert.Null(client.LastHardwareProfileRequest);
    }

    [Fact]
    public async Task SettingsWindowSavesChangedHardwareProfileThroughExistingLease()
    {
        FakeAgentClient client = new();
        using SettingsWindowViewModel viewModel = new(
            client,
            existingLeaseToken: "synthetic-existing-lease");

        await viewModel.LoadAsync();
        viewModel.SelectedHardwarePort = "COM998";
        viewModel.HardwareBaudRateText = "38400";
        viewModel.SelectedHardwareAudioInputId = "synthetic-audio-secondary";
        await viewModel.SaveAsync();

        Assert.Equal(
            new UpdateHardwareProfileRequest(
                "COM998",
                38_400,
                "synthetic-audio-secondary"),
            client.LastHardwareProfileRequest);
        Assert.Equal(0, client.LeasesAcquired);
        Assert.Equal(0, client.LeasesReleased);
        Assert.Contains("COM998", viewModel.HardwareSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InitialHardwareSetupDoesNotRequireAnOperatorProfile()
    {
        FakeAgentClient client = new() { HasOperatorProfile = false };
        using SettingsWindowViewModel viewModel = new(client);
        await viewModel.LoadAsync();
        viewModel.SelectedHardwarePort = "COM998";

        await viewModel.SaveAsync();

        Assert.True(viewModel.LastOperationSucceeded);
        Assert.Null(client.LastOperatorRequest);
        Assert.Equal("COM998", client.LastHardwareProfileRequest?.PortName);
        Assert.Equal(1, client.LeasesReleased);
    }

    [Fact]
    public async Task ClearingAnExistingCallsignDoesNotSilentlyDiscardTheEdit()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using SettingsWindowViewModel viewModel = new(client);
        await viewModel.LoadAsync();
        viewModel.Callsign = string.Empty;

        await viewModel.SaveAsync();

        Assert.False(viewModel.LastOperationSucceeded);
        Assert.Contains("позывной", viewModel.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Null(client.LastOperatorRequest);
        Assert.Equal(0, client.LeasesReleased);
    }

    [Fact]
    public async Task HardwareSaveTimeoutReportsFailureAndReleasesControl()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new() { HardwareSaveTimesOut = true };
        using SettingsWindowViewModel viewModel = new(client);
        await viewModel.LoadAsync();
        viewModel.SelectedHardwarePort = "COM998";

        Assert.False(await viewModel.SaveAllAsync());

        Assert.False(viewModel.IsBusy);
        Assert.Contains("не ответил вовремя", viewModel.StatusMessage, StringComparison.Ordinal);
        Assert.Equal(1, client.LeasesReleased);
        Assert.Null(client.LastTransmitBandsRequest);
    }

    [Fact]
    public async Task SettingsWindowDiscardDoesNotPersistEditedFieldsOrPendingCredential()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-settings-discard-{Guid.NewGuid():N}");
        string aiPath = Path.Combine(directory, "ai.json");
        string cwStylePath = Path.Combine(directory, "cw-style.json");
        FakeAgentClient client = new();
        FakeAiCredentialStore credentials = new();
        using DesktopCwStylePreferencesStore cwStyleStore = new(cwStylePath);
        try
        {
            using (SettingsWindowViewModel viewModel = new(
                client,
                aiSettingsStore: new AiProviderSettingsStore(aiPath),
                aiCredentialStore: credentials,
                cwStylePreferencesStore: cwStyleStore))
            {
                await viewModel.LoadAsync();
                viewModel.Callsign = "XX2TEST";
                viewModel.AiProviderId = "openai";
                viewModel.AiModel = "synthetic-model";
                viewModel.CwWordsPerMinuteText = "17";
                viewModel.UseHumanizedCwTiming = true;
                viewModel.SetPendingAiApiKey("synthetic-secret-value");
            }

            Assert.Null(client.LastOperatorRequest);
            Assert.Null(client.LastTransmitBandsRequest);
            Assert.False(File.Exists(aiPath));
            Assert.False(File.Exists(cwStylePath));
            Assert.Null(credentials.Read("provider.openai"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SettingsWindowSaveAllPersistsAgentAndAiSettingsTogether()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-settings-save-all-{Guid.NewGuid():N}");
        string aiPath = Path.Combine(directory, "ai.json");
        string cwStylePath = Path.Combine(directory, "cw-style.json");
        FakeAgentClient client = new();
        FakeAiCredentialStore credentials = new();
        using DesktopCwStylePreferencesStore cwStyleStore = new(cwStylePath);
        try
        {
            using SettingsWindowViewModel viewModel = new(
                client,
                aiSettingsStore: new AiProviderSettingsStore(aiPath),
                aiCredentialStore: credentials,
                cwStylePreferencesStore: cwStyleStore);
            await viewModel.LoadAsync();
            viewModel.Callsign = "XX2TEST";
            viewModel.AiProviderId = "openai";
            viewModel.AiModel = "synthetic-model";
            viewModel.AiMaximumHistoryTurnsText = "8";
            viewModel.CwWordsPerMinuteText = "17";
            viewModel.UseHumanizedCwTiming = true;
            viewModel.SetPendingAiApiKey("synthetic-secret-value");

            bool saved = await viewModel.SaveAllAsync();
            AiProviderSettings ai = await new AiProviderSettingsStore(aiPath).LoadAsync();
            DesktopCwStylePreferences? cwStyle = await cwStyleStore.LoadAsync();

            Assert.True(saved);
            Assert.True(viewModel.LastOperationSucceeded);
            Assert.Equal("XX2TEST", client.LastOperatorRequest?.Callsign);
            Assert.Equal("openai", ai.ProviderId);
            Assert.Equal("synthetic-model", ai.Model);
            Assert.Equal(new DesktopCwStylePreferences(17, true), cwStyle);
            Assert.Equal("synthetic-secret-value", credentials.Read("provider.openai"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SettingsSaveAllValidatesAiBeforeChangingHardwareOrOperator()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-settings-preflight-{Guid.NewGuid():N}");
        FakeAgentClient client = new();
        try
        {
            using SettingsWindowViewModel viewModel = new(client,
                aiSettingsStore: new AiProviderSettingsStore(Path.Combine(directory, "ai.json")),
                aiCredentialStore: new FakeAiCredentialStore());
            await viewModel.LoadAsync();
            viewModel.Callsign = "XX2TEST";
            viewModel.HardwareBaudRateText = "38400";
            viewModel.AiProviderId = "openai";
            viewModel.AiEndpoint = "invalid-endpoint";

            Assert.False(await viewModel.SaveAllAsync());
            Assert.Equal(0, client.LeasesAcquired);
            Assert.Null(client.LastOperatorRequest);
            Assert.Null(client.LastHardwareProfileRequest);
            Assert.False(File.Exists(Path.Combine(directory, "ai.json")));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task SettingsSaveAllReportsConfirmedSectionsAndRetryDoesNotRewriteHardwareOrCredential()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-settings-partial-{Guid.NewGuid():N}");
        string aiPath = Path.Combine(directory, "ai.json");
        FakeAgentClient client = new();
        FakeAiCredentialStore credentials = new();
        try
        {
            Directory.CreateDirectory(aiPath);
            using SettingsWindowViewModel viewModel = new(client,
                aiSettingsStore: new AiProviderSettingsStore(aiPath), aiCredentialStore: credentials);
            await viewModel.LoadAsync();
            viewModel.Callsign = "XX2TEST";
            viewModel.HardwareBaudRateText = "38400";
            viewModel.AiProviderId = "openai";
            viewModel.AiModel = "synthetic-model";
            viewModel.SetPendingAiApiKey("synthetic-secret-value");

            Assert.False(await viewModel.SaveAllAsync());
            Assert.Contains(UiText.Get("SettingsSavedHardware"), viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.Contains(UiText.Get("SettingsSavedOperator"), viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.Contains(UiText.Get("SettingsSavedAiCredential"), viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.Equal(1, credentials.SaveCount);
            Assert.Equal(1, client.HardwareSaveCount);
            Assert.Equal(1, client.OperatorSaveCount);

            Directory.Delete(aiPath);
            Assert.True(await viewModel.SaveAllAsync());
            Assert.Contains(UiText.Get("SettingsSavedAi"), viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(UiText.Get("SettingsSavedHardware"), viewModel.StatusMessage, StringComparison.Ordinal);
            Assert.Equal(1, credentials.SaveCount);
            Assert.Equal(1, client.HardwareSaveCount);
            Assert.Equal(1, client.OperatorSaveCount);
            Assert.Equal("provider.openai", (await new AiProviderSettingsStore(aiPath).LoadAsync()).CredentialId);

            DateTime savedAt = File.GetLastWriteTimeUtc(aiPath);
            Assert.True(await viewModel.SaveAllAsync());
            Assert.Equal(UiText.Get("SettingsNothingChanged"), viewModel.StatusMessage);
            Assert.Equal(savedAt, File.GetLastWriteTimeUtc(aiPath));
            Assert.Equal(1, client.LeasesAcquired);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DirectManualCwUsesAgentAndDoesNotLogMessageText()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        List<string> diagnostics = [];
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext(),
            diagnostics.Add)
        {
            FrequencyText = "14060000",
            TransmitText = "CQ XX0TEST",
            TransmitWpmText = "20",
            TransmitPowerText = "13",
            UseHumanizedCwTiming = true
        };

        await viewModel.InitializeAsync();
        await viewModel.SendCwAsync();

        Assert.Equal("CQ XX0TEST", client.LastSendRequest?.Text);
        Assert.Equal(AgentProtocol.ManualCwConfirmation, client.LastSendRequest?.Confirmation);
        Assert.True(client.LastSendRequest?.HumanizedTiming);
        Assert.NotEqual(0, client.LastSendRequest?.TimingSeed);
        Assert.Equal(1, client.LeasesAcquired);
        Assert.Equal(1, client.LeasesReleased);
        Assert.Equal(180, client.LastLeaseDurationSeconds);
        Assert.DoesNotContain(
            diagnostics,
            item => item.Contains("CQ XX0TEST", StringComparison.Ordinal));
        Assert.Contains("радио восстановлено", viewModel.TransmitState, StringComparison.Ordinal);
        OperatorTrafficItem traffic = Assert.Single(viewModel.TrafficMessages);
        Assert.Equal(OperatorTrafficDirection.Transmitted, traffic.Direction);
        Assert.Equal("CQ XX0TEST", traffic.Text);
        Assert.Equal(14_060_000, traffic.FrequencyHz);
        Assert.Contains("MHz", traffic.MetadataText, StringComparison.Ordinal);
        Assert.False(viewModel.IsTransmitLiveActive);
        Assert.Equal(100, viewModel.TransmitProgressPercent);
        Assert.Equal("CQ XX0TEST", viewModel.TransmitTextCompleted);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task FirstManualSendLeavesServerRadioReadyForTheReply(bool loseConnectionAfterSend, bool? receptionReady)
    {
        FakeAgentClient client = new()
        {
            SessionEnabled = true,
            FailLeaseRelease = loseConnectionAfterSend,
            ReceptionAfterManualSend = receptionReady
        };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        model.FrequencyText = "14060000";
        model.TransmitText = "CQ DE XX0TEST K";

        await model.SendCwAsync();

        Assert.Equal(1, client.SendCalls);
        Assert.Equal(0, client.StopCalls);
        Assert.Equal(0, client.AudioStartCalls);
        Assert.Equal(AgentDeviceConnectionState.Connected, (await client.GetStatusAsync()).Radio.ConnectionState);
        string expected = UiText.Format("CharactersSentRadioRestored", "CQ DE XX0TEST K".Length);
        if (receptionReady is false) expected += " " + UiText.Get("CwReplyAudioOff");
        Assert.Equal(expected, model.TransmitState);
    }

    [Fact]
    public async Task RejectedControlBeforeManualSendLeavesTheOtherOperatorAlone()
    {
        FakeAgentClient client = new() { SessionEnabled = true, RejectLease = true };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext());
        await model.InitializeAsync();
        model.TransmitText = "CQ DE XX0TEST K";
        model.FrequencyText = "14060000";

        await model.SendCwAsync();

        Assert.Equal(0, client.SendCalls);
        Assert.Equal(0, client.StopCalls);
        Assert.Equal(UiText.Get("CwTextNotSent"), model.TransmitState);
    }

    [Fact]
    public async Task ManualSendRemainsAvailableForWorkedCallsign()
    {
        FakeAgentClient client = new()
        {
            LogbookStartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5)
        };
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            FrequencyText = "14060000",
            TransmitText = "XX1TEST DE XX0TEST TU",
            SelectedRunMode = AgentRunMode.Manual
        };

        await viewModel.InitializeAsync();
        await viewModel.SendCwAsync();

        Assert.Equal(1, client.SendCalls);
        Assert.Equal("XX1TEST DE XX0TEST TU", client.LastSendRequest?.Text);
    }

    [Fact]
    public async Task SemiAutomaticWorkedWarningStillAllowsExplicitOverrideSend()
    {
        FakeAgentClient client = new()
        {
            LogbookStartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5),
            PublishDecodedEvent = true,
            DecodedText = "CQ CQ DE XX1TEST K"
        };
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            SelectedRunMode = AgentRunMode.SemiAutomatic,
            FrequencyText = "14060000"
        };

        await viewModel.InitializeAsync();
        await WaitUntilAsync(() =>
            viewModel.QsoExplanation.Contains("XX1TEST", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(viewModel.TransmitText));
        Assert.Contains("XX1TEST", viewModel.QsoExplanation, StringComparison.Ordinal);
        string prepared = viewModel.TransmitText;
        await viewModel.SendCwAsync();

        Assert.Equal(1, client.SendCalls);
        Assert.Equal(prepared, client.LastSendRequest?.Text);
    }

    [Theory]
    [InlineData(AgentRunMode.Manual)]
    [InlineData(AgentRunMode.SemiAutomatic)]
    public async Task OperatorTxRoutesKeepTextMorseAndProgressVisibleUntilRx(
        AgentRunMode runMode)
    {
        const string transmittedText = "XX1TEST DE XX0TEST R R";
        FakeAgentClient client = new() { PauseManualCwSend = true };
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            SelectedRunMode = runMode,
            FrequencyText = "14060000",
            TransmitText = transmittedText,
            TransmitWpmText = "20",
            TransmitPowerText = "13"
        };

        await viewModel.InitializeAsync();
        Task send = viewModel.SendCwAsync();
        await WaitUntilAsync(() => viewModel.IsTransmitLiveActive);
        viewModel.ApplyTransmitVisualizationFrame(TimeSpan.FromMilliseconds(500));

        AssertActiveTransmitVisualization(viewModel, transmittedText);

        client.ReleaseManualCwSend();
        await send;

        AssertCompletedTransmitVisualization(viewModel, transmittedText);
    }

    [Theory]
    [InlineData(AgentRunMode.Manual)]
    [InlineData(AgentRunMode.SemiAutomatic)]
    public async Task LateHardwareStartCannotRestartCompletedTransmitVisualization(
        AgentRunMode runMode)
    {
        const string transmittedText = "XX1TEST DE XX0TEST R";
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            SelectedRunMode = runMode,
            FrequencyText = "14060000",
            TransmitText = transmittedText,
            TransmitWpmText = "20",
            TransmitPowerText = "13"
        };

        await viewModel.InitializeAsync();
        await viewModel.SendCwAsync();
        AssertCompletedTransmitVisualization(viewModel, transmittedText);

        TaskCompletionSource observed = new(
            TaskCreationOptions.RunContinuationsAsynchronously);
        viewModel.AgentEventReceived += agentEvent =>
        {
            if (agentEvent.Type == AgentEventType.CwTransmitStarted)
            {
                observed.TrySetResult();
            }
        };
        client.PublishEvent(
            AgentEventType.CwTransmitStarted,
            "Synthetic delayed physical CW transmit start.");
        await observed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(80);

        AssertCompletedTransmitVisualization(viewModel, transmittedText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RobotTxRoutesKeepTextMorseAndProgressVisibleUntilRx(bool aiRobot)
    {
        const string transmittedText = "CQ CQ DE XX0TEST XX0TEST K";
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());

        if (aiRobot)
        {
            viewModel.ApplyAiRobotProgress(
                new AiRobotAgentProgress(
                    "transmitting_cq",
                    RemoteCallsign: null,
                    TransmitText: transmittedText,
                    MessagesSent: 0,
                    Detail: "Synthetic AI CQ"));
        }
        else
        {
            viewModel.ApplyCqRobotProgress(
                new QsoRobotAgentProgress(
                    "transmitting_cq",
                    CqCallsSent: 0,
                    MaximumCqCalls: 3,
                    SuggestionKind: QsoSuggestionKind.CallCq,
                    TransmitText: transmittedText));
        }

        viewModel.StartTransmitVisualizationFromHardware();
        viewModel.ApplyTransmitVisualizationFrame(TimeSpan.FromMilliseconds(500));

        AssertActiveTransmitVisualization(viewModel, transmittedText);

        if (aiRobot)
        {
            viewModel.RecordAiRobotTransmission(
                new AiRobotAgentAuditEvent(
                    Sequence: 1,
                    ProviderId: "offline",
                    ProviderUsesNetwork: false,
                    ProviderCalled: false,
                    ReceivedCharacters: 0,
                    ReplyCharacters: 0,
                    HistoryTurns: 0,
                    SharedFacts: 0,
                    AiDecision: "local-cq",
                    MessageCharacters: transmittedText.Length,
                    EstimatedDurationSeconds: 5,
                    AgentPolicyDecision: "allowed",
                    AgentAccepted: true,
                    RadioStateRestored: true,
                    FrequencyHz: 14_063_000));
        }
        else
        {
            viewModel.RecordRobotTransmission(
                new QsoRobotAgentAuditEvent(
                    Sequence: 1,
                    SuggestionKind: QsoSuggestionKind.CallCq,
                    CharacterCount: transmittedText.Length,
                    EstimatedDurationSeconds: 5,
                    PolicyDecision: "allowed",
                    AgentAccepted: true,
                    RadioStateRestored: true,
                    FrequencyHz: 14_063_000));
        }

        AssertCompletedTransmitVisualization(viewModel, transmittedText);
    }

    [Fact]
    public void CqRobotShowsCurrentTextAndLogsOnlyAgentAcceptedTransmission()
    {
        using RussianTextScope language = new();
        List<string> diagnostics = [];
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext(),
            diagnostics.Add);
        QsoRobotAgentProgress progress = new(
            "transmitting_cq",
            CqCallsSent: 0,
            MaximumCqCalls: 3,
            SuggestionKind: QsoSuggestionKind.CallCq,
            TransmitText: "CQ CQ DE XX0TEST XX0TEST K");

        viewModel.ApplyCqRobotProgress(progress);

        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", viewModel.TransmitText);
        Assert.False(viewModel.IsTransmitLiveActive);
        Assert.Equal(0, viewModel.TransmitProgressPercent);
        Assert.Contains("ПОДГОТОВКА", viewModel.TransmitLiveState, StringComparison.Ordinal);
        Assert.Empty(viewModel.TrafficMessages);

        viewModel.StartTransmitVisualizationFromHardware();
        Assert.True(viewModel.IsTransmitLiveActive);
        Assert.Contains("ПЕРЕДАЧА В ЭФИРЕ", viewModel.TransmitLiveState, StringComparison.Ordinal);
        viewModel.ApplyTransmitVisualizationFrame(TimeSpan.MaxValue);
        Assert.Equal(100, viewModel.TransmitProgressPercent);
        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", viewModel.TransmitTextCompleted);

        viewModel.RecordRobotTransmission(
            new QsoRobotAgentAuditEvent(
                1,
                QsoSuggestionKind.CallCq,
                24,
                10,
                "allowed",
                AgentAccepted: true,
                RadioStateRestored: true,
                FrequencyHz: 14_063_000));

        OperatorTrafficItem traffic = Assert.Single(viewModel.TrafficMessages);
        Assert.False(viewModel.IsTransmitLiveActive);
        Assert.Equal(OperatorTrafficDirection.Transmitted, traffic.Direction);
        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", traffic.Text);
        Assert.Equal(14_063_000, traffic.FrequencyHz);
        Assert.DoesNotContain(
            diagnostics,
            item => item.Contains("CQ CQ DE XX0TEST", StringComparison.Ordinal));
    }

    [Fact]
    public void AiRobotAcceptedTransmissionIsAddedToTrafficWithFrequency()
    {
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());
        viewModel.ApplyAiRobotProgress(
            new AiRobotAgentProgress(
                "transmitting",
                "XX1TEST",
                "XX1TEST DE XX0TEST R R",
                MessagesSent: 0,
                Detail: "Synthetic AI TX"));

        viewModel.RecordAiRobotTransmission(
            new AiRobotAgentAuditEvent(
                Sequence: 1,
                ProviderId: "offline",
                ProviderUsesNetwork: false,
                ProviderCalled: true,
                ReceivedCharacters: 8,
                ReplyCharacters: 20,
                HistoryTurns: 1,
                SharedFacts: 0,
                AiDecision: "allowed",
                MessageCharacters: 20,
                EstimatedDurationSeconds: 5,
                AgentPolicyDecision: "allowed",
                AgentAccepted: true,
                RadioStateRestored: true,
                FrequencyHz: 14_063_000));

        OperatorTrafficItem traffic = Assert.Single(viewModel.TrafficMessages);
        Assert.Equal(OperatorTrafficDirection.Transmitted, traffic.Direction);
        Assert.Equal("XX1TEST DE XX0TEST R R", traffic.Text);
        Assert.Equal(14_063_000, traffic.FrequencyHz);
        Assert.Contains(
            UiText.Get("AiRobotTxRxConfirmed"),
            traffic.MetadataText,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AiRobotPeriodicCqProgressShowsCountdownAndNextCall()
    {
        using RussianTextScope language = new();
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());

        viewModel.ApplyAiRobotProgress(
            new AiRobotAgentProgress(
                "awaiting_cq_reply",
                RemoteCallsign: null,
                TransmitText: null,
                MessagesSent: 0,
                Detail: "CQ передан; жду ответ.",
                DeadlineUtc: DateTimeOffset.UtcNow.AddSeconds(25),
                CqCallsSent: 1,
                MaximumCqCalls: 3,
                CqCycleNumber: 1));

        Assert.Equal("AI · RX", viewModel.CqRobotActivity);
        Assert.Equal("Ожидание ответа на CQ", viewModel.QsoPhaseText);
        Assert.Contains("CQ 2/3", viewModel.AutomationNextTitle, StringComparison.Ordinal);
        Assert.Contains("ещё", viewModel.AutomationCurrentTiming, StringComparison.Ordinal);
    }

    [Fact]
    public void CqPatrolShowsReceivePauseAndNextSeriesInsteadOfFinishedState()
    {
        using RussianTextScope language = new();
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());

        viewModel.ApplyCqRobotProgress(
            new QsoRobotAgentProgress(
                "patrol_listening",
                CqCallsSent: 0,
                MaximumCqCalls: 3,
                DeadlineUtc: DateTimeOffset.UtcNow.AddMinutes(5),
                CqCycleNumber: 2,
                TotalTransmissions: 3));

        Assert.Equal("RX · ПРИЁМ", viewModel.CqRobotActivity);
        Assert.Contains("Серия 2", viewModel.CqRobotCurrentAction, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectedRobotTransmissionIsNotShownAsSent()
    {
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());
        viewModel.ApplyCqRobotProgress(
            new QsoRobotAgentProgress(
                "transmitting_cq",
                CqCallsSent: 0,
                MaximumCqCalls: 1,
                SuggestionKind: QsoSuggestionKind.CallCq,
                TransmitText: "CQ DE XX0TEST K"));

        viewModel.RecordRobotTransmission(
            new QsoRobotAgentAuditEvent(
                1,
                QsoSuggestionKind.CallCq,
                14,
                6,
                "blocked",
                AgentAccepted: false,
                RadioStateRestored: true));

        Assert.Empty(viewModel.TrafficMessages);
    }

    [Theory]
    [InlineData(AgentRunMode.Manual)]
    [InlineData(AgentRunMode.SemiAutomatic)]
    public async Task OneSendCommandTransmitsEditedTextOnceAndIgnoresRepeatWhileBusy(AgentRunMode mode)
    {
        FakeAgentClient client = new() { PauseManualCwSend = true };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext())
        {
            FrequencyText = "14060000",
            SelectedRunMode = mode
        };
        await model.InitializeAsync();
        Assert.False(model.SendCwCommand.CanExecute(null));
        await model.TakeControlAsync();
        if (mode == AgentRunMode.SemiAutomatic) await model.GiveCqAsync();
        model.TransmitText = "CQ DE XX0TEST K";
        Assert.Equal(0, client.SendCalls);
        Assert.True(model.SendCwCommand.CanExecute(null));
        model.SendCwCommand.Execute(null);
        try
        {
            await WaitUntilAsync(() => client.SendCalls == 1);
            Assert.Equal("CQ DE XX0TEST K", client.LastSendRequest?.Text);
            Assert.Equal(AgentProtocol.ManualCwConfirmation, client.LastSendRequest?.Confirmation);
            Assert.True(model.EmergencyStopCommand.CanExecute(null));
            Assert.False(model.SendCwCommand.CanExecute(null));
            model.SendCwCommand.Execute(null);
            await model.SendCwAsync();
            Assert.Equal(1, client.SendCalls);
        }
        finally
        {
            client.ReleaseManualCwSend();
        }
        await WaitUntilAsync(() => model.SendCwCommand.CanExecute(null));
        Assert.Equal(1, client.SendCalls);
    }

    [Fact]
    public async Task ManualCwOutsideRecommendedSegmentIsRejectedBeforeTransmission()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            FrequencyText = "144550000",
            TransmitText = "E"
        };

        await viewModel.SendCwAsync();

        Assert.Equal(0, client.LeasesAcquired);
        Assert.Contains("CW-сегмента", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManualCwWatchdogRequestsIndependentStopWhenAgentDoesNotFinish()
    {
        FakeAgentClient client = new() { HangManualCwSend = true };
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext(),
            transmissionSafetyMargin: TimeSpan.FromMilliseconds(20))
        {
            FrequencyText = "14060000",
            TransmitText = "E",
            TransmitWpmText = "48"
        };

        await viewModel.InitializeAsync();
        await viewModel.SendCwAsync();

        Assert.True(client.StopCalls >= 1);
        Assert.Equal(UiText.Get("ErrorOrTimeoutSTOPRestoreRequested"), viewModel.TransmitState);
        Assert.Equal(UiText.Get("TXWatchdogExceededTheEstimatedDeadlineAndRequestedSTOPRestore"), viewModel.StatusMessage);
    }

    [Fact]
    public async Task SemiAutomaticModeTurnsDecodedCqIntoEditableConfirmedReply()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new()
        {
            PublishDecodedEvent = true,
            DecodedText = "CQ CQ DE XX1TEST K"
        };
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            SelectedRunMode = AgentRunMode.SemiAutomatic,
            FrequencyText = "14060000"
        };

        await viewModel.InitializeAsync();
        await WaitUntilAsync(() => viewModel.QsoRemoteCallsign == "XX1TEST");

        Assert.Equal("Ответ на CQ подготовлен", viewModel.QsoPhaseText);
        Assert.Contains("XX1TEST", viewModel.TransmitText, StringComparison.Ordinal);
        Assert.Contains("Обнаружены CQ", viewModel.QsoExplanation, StringComparison.Ordinal);

        viewModel.TransmitText = "XX1TEST DE XX0TEST K";
        await viewModel.SendCwAsync();

        Assert.Equal("Ожидание обмена", viewModel.QsoPhaseText);
        Assert.Equal("XX1TEST DE XX0TEST K", client.LastSendRequest?.Text);
    }

    [Fact]
    public async Task SelectedReceivedTrafficCanPrepareEditableQsoReplyWithoutTransmitting()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext());
        await viewModel.InitializeAsync();

        viewModel.PrepareQsoFromTraffic(
            new OperatorTrafficItem(
                DateTimeOffset.UnixEpoch,
                OperatorTrafficDirection.Received,
                "CQ CQ DE XX1TEST K",
                "700 Hz · 12 WPM",
                12));

        Assert.Equal(AgentRunMode.SemiAutomatic, viewModel.SelectedRunMode);
        Assert.Equal("XX1TEST", viewModel.QsoRemoteCallsign);
        Assert.Contains("XX1TEST", viewModel.TransmitText, StringComparison.Ordinal);
        Assert.Equal(0, client.SendCalls);
    }

    [Fact]
    public async Task ContinueSelectedTrafficPreservesQsoAndPreparesClosing()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext())
        { FrequencyText = "14060000", TransmitWpmText = "24" };
        await viewModel.InitializeAsync();
        viewModel.PrepareQsoFromTraffic(new(DateTimeOffset.UtcNow, OperatorTrafficDirection.Received,
            "CQ CQ DE XX1TEST K", "", 24));
        await viewModel.SendCwAsync();
        Assert.Equal(1, client.SendCalls);
        viewModel.PrepareQsoFromTraffic(new(DateTimeOffset.UtcNow, OperatorTrafficDirection.Received,
            "XX0TEST DE XX1TEST UR RST 579 579 BK", "", 24));
        Assert.Contains("RST 599", viewModel.TransmitText, StringComparison.Ordinal);
        await viewModel.SendCwAsync();
        Assert.Equal(2, client.SendCalls);
        viewModel.PrepareQsoFromTraffic(new(DateTimeOffset.UtcNow, OperatorTrafficDirection.Received,
            "XX0TEST DE XX1TEST TU 73 SK", "", 24));
        Assert.Contains("TU 73 SK", viewModel.TransmitText, StringComparison.Ordinal);
        await viewModel.SendCwAsync();
        Assert.Equal(3, client.SendCalls);
        Assert.Empty(viewModel.TransmitText);
    }

    [Fact]
    public async Task DirectedCallAfterManualCqProducesExchangeWithoutAnotherCq()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client, new InlineSynchronizationContext());
        await viewModel.InitializeAsync();
        viewModel.PrepareQsoFromTraffic(new(DateTimeOffset.UtcNow, OperatorTrafficDirection.Received,
            "XX0TEST DE XX1TEST XX1TEST K", "", 20));
        Assert.Contains("RST 599", viewModel.TransmitText, StringComparison.Ordinal);
        Assert.Equal("XX1TEST", viewModel.QsoRemoteCallsign);
        Assert.Equal(0, client.SendCalls);
    }

    [Fact]
    public async Task GiveCqPreparesEditableTextAndOnlyExplicitSendTransmits()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            SelectedRunMode = AgentRunMode.SemiAutomatic,
            FrequencyText = "14060000"
        };

        await viewModel.InitializeAsync();
        await viewModel.GiveCqAsync();

        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", viewModel.TransmitText);
        Assert.Equal(0, client.SendCalls);
        Assert.Equal(0, client.ConnectCalls);
        Assert.Equal(0, client.AudioStartCalls);
        Assert.Equal(0, client.ReceiveStartCalls);
        Assert.Null(client.Configuration);
        viewModel.TransmitText = "CQ DE XX0TEST K";
        await viewModel.StartListeningAsync();
        Assert.Equal(0, client.SendCalls);
        await viewModel.SendCwAsync();
        Assert.Equal(1, client.SendCalls);
        Assert.Equal("CQ DE XX0TEST K", client.LastSendRequest?.Text);
        Assert.Equal(AgentProtocol.ManualCwConfirmation, client.LastSendRequest?.Confirmation);
        Assert.Equal("Ожидание ответа на CQ", viewModel.QsoPhaseText);

        client.PublishDecoded("XX0TEST DE XX1TEST K");
        await WaitUntilAsync(() => viewModel.QsoPhaseText == "Обмен подготовлен");

        Assert.Equal("XX1TEST", viewModel.QsoRemoteCallsign);
        Assert.Contains("RST 599", viewModel.TransmitText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ManuallyTypedOwnCqMovesSemiAutomaticModeToAwaitingAnswer()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            SelectedRunMode = AgentRunMode.SemiAutomatic,
            FrequencyText = "14060000",
            TransmitText = "CQ CQ DE XX0TEST XX0TEST K"
        };

        await viewModel.InitializeAsync();
        await viewModel.SendCwAsync();

        Assert.Equal("Ожидание ответа на CQ", viewModel.QsoPhaseText);
        Assert.Contains("CQ отправлен вручную", viewModel.QsoExplanation, StringComparison.Ordinal);

        client.PublishDecoded("NOISE E T ?");
        await WaitUntilAsync(() => viewModel.QsoExplanation.Contains(
            "ответ с вашим позывным",
            StringComparison.Ordinal));

        client.PublishDecoded("XX0TEST DE XX1TEST K");
        await WaitUntilAsync(() => viewModel.QsoPhaseText == "Обмен подготовлен");

        Assert.Equal("XX1TEST", viewModel.QsoRemoteCallsign);
        Assert.Contains("RST 599", viewModel.TransmitText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SemiAutomaticModeCombinesFragmentsAndCompletesSyntheticQsoToAdif()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            SelectedRunMode = AgentRunMode.SemiAutomatic,
            FrequencyText = "14060000"
        };

        await viewModel.InitializeAsync();
        client.PublishDecoded("CQ CQ DE");
        client.PublishDecoded("XX1TEST K");
        await WaitUntilAsync(() => viewModel.QsoPhaseText == "Ответ на CQ подготовлен");

        viewModel.TransmitText = "XX1TEST DE XX0TEST K";
        await viewModel.SendCwAsync();
        Assert.Equal("Ожидание обмена", viewModel.QsoPhaseText);

        string activeDraft = viewModel.TransmitText;
        await viewModel.GiveCqAsync();
        Assert.Equal("XX1TEST", viewModel.QsoRemoteCallsign);
        Assert.Equal("Ожидание обмена", viewModel.QsoPhaseText);
        Assert.Equal(activeDraft, viewModel.TransmitText);
        Assert.Equal(1, client.SendCalls);

        client.PublishDecoded("XX0TEST DE XX1TEST UR");
        client.PublishDecoded("RST 579 579 BK");
        await WaitUntilAsync(() => viewModel.QsoPhaseText == "Обмен подготовлен");
        await viewModel.SendCwAsync();
        Assert.Equal("Ожидание завершения", viewModel.QsoPhaseText);

        client.PublishDecoded("XX0TEST DE XX1TEST TU");
        client.PublishDecoded("73 SK");
        await WaitUntilAsync(() => viewModel.QsoPhaseText == "Завершение подготовлено");
        await viewModel.SendCwAsync();

        Assert.Equal("QSO завершено", viewModel.QsoPhaseText);
        Assert.Equal(3, client.SendCalls);
        Assert.Equal("XX1TEST", client.LastQsoLogRequest?.Callsign);
        Assert.Equal("599", client.LastQsoLogRequest?.RstSent);
        Assert.Equal("579", client.LastQsoLogRequest?.RstReceived);
        Assert.Equal("2 QSO · ADIF", viewModel.QsoLogSummary);
        Assert.True(viewModel.IsQsoCompletionVisible);
        Assert.Contains("XX1TEST", viewModel.QsoCompletionTitle, StringComparison.Ordinal);
        Assert.Equal(string.Empty, viewModel.TransmitText);
        Assert.Equal(1, client.AppendQsoLogCalls);

        client.PublishDecoded("XX0TEST DE XX1TEST 73 SK");
        await WaitUntilAsync(() => viewModel.QsoPhaseText == "Завершение подготовлено" &&
            viewModel.QsoExplanation.Contains("повтор", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("повтор", viewModel.QsoExplanation, StringComparison.OrdinalIgnoreCase);
        await viewModel.SendCwAsync();

        Assert.Equal(4, client.SendCalls);
        Assert.Equal(1, client.AppendQsoLogCalls);
        Assert.Equal(string.Empty, viewModel.TransmitText);
        Assert.True(viewModel.IsQsoCompletionVisible);

        await viewModel.GiveCqAsync();
        Assert.Equal("CQ CQ DE XX0TEST XX0TEST K", viewModel.TransmitText);
        Assert.Equal("—", viewModel.QsoRemoteCallsign);
        Assert.False(viewModel.IsQsoCompletionVisible);
        Assert.Equal(4, client.SendCalls);
        Assert.Equal(1, client.AppendQsoLogCalls);
    }

    [Fact]
    public void HeaderReflectsSelectedInteractiveMode()
    {
        using RussianTextScope language = new();
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());

        Assert.Equal("Ручной режим · локальный сервер", viewModel.RunModeTitle);

        viewModel.SelectedRunMode = AgentRunMode.SemiAutomatic;

        Assert.Equal("Полуавтоматический режим · локальный сервер", viewModel.RunModeTitle);
    }

    [Fact]
    public void QsoRobotStrategiesExplicitlyControlOwnCqSchedule()
    {
        using RussianTextScope language = new();
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext());

        Assert.Equal("Только отвечать на CQ", viewModel.SelectedQsoRobotStrategy.DisplayName);
        Assert.False(viewModel.AreCqScheduleSettingsEnabled);

        viewModel.SelectedQsoRobotStrategy = viewModel.AvailableQsoRobotStrategies
            .Single(static item => item.InitiateCq);

        Assert.True(viewModel.AreCqScheduleSettingsEnabled);
    }

    [Fact]
    public async Task CqRobotGuiRefusesArmWhenNormalAgentCapabilityIsDisabled()
    {
        int confirmations = 0;
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext(),
            confirmCqRobotArm: _ =>
            {
                confirmations++;
                return true;
            })
        {
            SelectedRunMode = AgentRunMode.QsoRobot,
            FrequencyText = "14060000"
        };

        await viewModel.InitializeAsync();
        await viewModel.StartCqRobotAsync();

        Assert.Equal(0, confirmations);
        Assert.Contains("CWCopilot.Agent.exe", viewModel.StatusMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task X6100WithoutAudioOutputFiltersBandsAndShowsReceiveOnly()
    {
        FakeAgentClient client = new()
        {
            RadioModelId = "xiegu-x6100"
        };
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext());

        await viewModel.InitializeAsync();
        await viewModel.TakeControlAsync();

        Assert.DoesNotContain(viewModel.AvailableBands, static band => band.Name == "2 m");
        Assert.DoesNotContain(viewModel.AvailableBands, static band => band.Name == "70 cm");
        Assert.Contains(viewModel.AvailableBands, static band => band.Name == "20 m");
        Assert.Contains(viewModel.AvailableBands, static band => band.Name == "6 m");
        Assert.DoesNotContain(AgentRadioMode.Data, viewModel.AvailableModes);
        Assert.Contains("X6100", viewModel.RadioCapabilityNotice, StringComparison.Ordinal);
        viewModel.SelectedRunMode = AgentRunMode.SemiAutomatic;
        Assert.False(viewModel.SendCwCommand.CanExecute(null));
        Assert.True(viewModel.GiveCqCommand.CanExecute(null));
        await viewModel.GiveCqAsync();
        Assert.Contains("CQ CQ DE XX0TEST", viewModel.TransmitText, StringComparison.Ordinal);
        Assert.Equal(0, client.SendCalls);
    }

    [Fact]
    public async Task X6100WithSelectedOutputCanSendFromTheOperatorPanel()
    {
        FakeAgentClient client = new() { RadioModelId = "xiegu-x6100", CwAudioOutputName = "Synthetic X6100 USB" };
        using MainWindowViewModel model = new(client, new InlineSynchronizationContext())
        { FrequencyText = "14060000", TransmitText = "CQ DE XX0TEST", TransmitWpmText = "20", TransmitPowerText = "13" };
        await model.InitializeAsync();
        await model.TakeControlAsync();
        Assert.True(model.SendCwCommand.CanExecute(null));
        await model.SendCwAsync();
        Assert.Equal("CQ DE XX0TEST", client.LastSendRequest?.Text);
        Assert.Contains("USB", model.RadioCapabilityNotice, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("simulator")]
    [InlineData("virtual-cw")]
    [InlineData("training-radio")]
    public async Task VirtualRadioAllowsManualTextCw(string radioModelId)
    {
        FakeAgentClient client = new()
        {
            RadioModelId = radioModelId
        };
        using MainWindowViewModel viewModel = new(
            client,
            new InlineSynchronizationContext())
        {
            FrequencyText = "14060000",
            TransmitText = "CQ DE XX0TEST",
            TransmitWpmText = "20",
            TransmitPowerText = "13"
        };

        await viewModel.InitializeAsync();
        await viewModel.TakeControlAsync();

        Assert.True(viewModel.SendCwCommand.CanExecute(null));
        await viewModel.SendCwAsync();
        Assert.Equal("CQ DE XX0TEST", client.LastSendRequest?.Text);
        Assert.Equal(1, client.SendCalls);
    }

    [Fact]
    public async Task AiPreviewCreatesEditableReplyButNeverCallsTx()
    {
        using RussianTextScope language = new();
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-preview-{Guid.NewGuid():N}");
        try
        {
            AiProviderSettingsStore store = new(Path.Combine(directory, "ai.json"));
            await store.SaveAsync(new AiProviderSettings(
                ProviderId: "offline-deterministic",
                PreviewEnabled: false));
            FakeAgentClient client = new();
            using MainWindowViewModel viewModel = new(
                client,
                new InlineSynchronizationContext(),
                aiSettingsStore: store,
                aiCredentialStore: new FakeAiCredentialStore())
            {
                SelectedRunMode = AgentRunMode.AiRobot
            };

            await viewModel.InitializeAsync();
            await viewModel.ReloadAiConfigurationAsync();
            client.PublishDecoded("XX0TEST DE XX1TEST WX BK");
            const string expectedReply = "XX1TEST DE XX0TEST WX HR FINE BK";
            string expectedExplanation = UiText.Get("SendDraftHint");
            // InlineSynchronizationContext публикует свойства на потоке события;
            // готовый заголовок появляется раньше пояснения в том же обновлении.
            await WaitUntilAsync(() => viewModel.QsoPhaseText == UiText.Get("AiPreviewReady") &&
                viewModel.TransmitText == expectedReply &&
                viewModel.QsoExplanation.Contains(expectedExplanation, StringComparison.Ordinal));

            Assert.Contains("ИИ-робот", viewModel.RunModeTitle, StringComparison.Ordinal);
            Assert.Equal(UiText.Get("AiPreviewReady"), viewModel.QsoPhaseText);
            Assert.Equal(expectedReply, viewModel.TransmitText);
            Assert.Contains(expectedExplanation, viewModel.QsoExplanation, StringComparison.Ordinal);
            Assert.Equal(0, client.SendCalls);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AiNetworkPreviewDoesNotCreateTransportWithoutExplicitConsent()
    {
        using RussianTextScope language = new();
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-ai-preview-{Guid.NewGuid():N}");
        try
        {
            AiProviderSettingsStore store = new(Path.Combine(directory, "ai.json"));
            await store.SaveAsync(new AiProviderSettings(
                ProviderId: "openai",
                Model: "synthetic-model",
                Endpoint: "https://api.openai.com/v1",
                CredentialId: "provider.openai",
                PreviewEnabled: false));
            int transportCreations = 0;
            AiConversationProviderFactory factory = new(() =>
            {
                transportCreations++;
                return new SyntheticAiTransport(
                    """
                    {"choices":[{"message":{"content":"TNX FER TEST"}}]}
                    """);
            });
            FakeAgentClient client = new();
            FakeAiCredentialStore credentials = new();
            credentials.Save("provider.openai", "synthetic-secret-value");
            using MainWindowViewModel viewModel = new(
                client,
                new InlineSynchronizationContext(),
                aiSettingsStore: store,
                aiCredentialStore: credentials,
                aiProviderFactory: factory)
            {
                SelectedRunMode = AgentRunMode.AiRobot
            };

            await viewModel.InitializeAsync();
            await viewModel.ReloadAiConfigurationAsync();
            client.PublishDecoded("XX0TEST DE XX1TEST WX BK");
            await WaitUntilAsync(() => viewModel.QsoExplanation.Contains(
                "выключено",
                StringComparison.Ordinal));

            Assert.Equal(UiText.Get("AiPreviewBlocked"), viewModel.QsoPhaseText);
            Assert.Contains("выключено", viewModel.QsoExplanation, StringComparison.Ordinal);
            Assert.Equal(0, transportCreations);
            Assert.Equal(0, client.SendCalls);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AiRobotShowsActionableReadinessCardWhenCredentialIsMissing()
    {
        using RussianTextScope language = new();
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-ai-readiness-{Guid.NewGuid():N}");
        try
        {
            AiProviderSettingsStore store = new(Path.Combine(directory, "ai.json"));
            await store.SaveAsync(new AiProviderSettings(
                Enabled: true,
                PreviewEnabled: true,
                ProviderId: "yandex",
                Model: "gpt://synthetic-folder/yandexgpt-lite"));
            using MainWindowViewModel viewModel = new(
                new FakeAgentClient(),
                new InlineSynchronizationContext(),
                aiSettingsStore: store,
                aiCredentialStore: new FakeAiCredentialStore());

            await viewModel.InitializeAsync();
            await viewModel.TakeControlAsync();
            viewModel.SelectedRunMode = AgentRunMode.AiRobot;
            await viewModel.ReloadAiConfigurationAsync();

            Assert.True(viewModel.StartAiRobotCommand.CanExecute(null));
            Assert.True(viewModel.HasAiRobotReadinessIssue);
            Assert.Contains("API-ключ", viewModel.AiRobotReadinessMessage, StringComparison.Ordinal);

            await viewModel.StartAiRobotAsync();

            Assert.Equal("Нужно настроить AI", viewModel.QsoPhaseText);
            Assert.Contains("API-ключ", viewModel.QsoExplanation, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void AiRobotCompletionProgressShowsProminentCompletionAndClearsDraft()
    {
        using RussianTextScope language = new();
        using MainWindowViewModel viewModel = new(
            new FakeAgentClient(),
            new InlineSynchronizationContext())
        {
            TransmitText = "XX1TEST DE XX0TEST TU 73 SK"
        };

        viewModel.ApplyAiRobotProgress(new AiRobotAgentProgress(
            "closing_guard",
            "XX1TEST",
            null,
            2,
            "formal_qso_completed",
            DeadlineUtc: DateTimeOffset.UtcNow.AddSeconds(20)));

        Assert.True(viewModel.IsQsoCompletionVisible);
        Assert.Contains("XX1TEST", viewModel.QsoCompletionTitle, StringComparison.Ordinal);
        Assert.Equal(string.Empty, viewModel.TransmitText);
        Assert.Equal("QSO завершено", viewModel.QsoPhaseText);
    }

    [Fact]
    public async Task LogbookWindowDisplaysPrivateEntriesWithoutWritingDiagnostics()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using LogbookWindowViewModel viewModel = new(client);

        await viewModel.LoadAsync();

        Assert.Single(viewModel.Entries);
        Assert.Contains("XX1TEST", viewModel.Entries[0], StringComparison.Ordinal);
        Assert.Contains("Всего QSO: 1", viewModel.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenLogbookAddsQsoLoggedEventExactlyOnce()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new();
        using LogbookWindowViewModel viewModel = new(client);
        await viewModel.LoadAsync();
        AgentLogbookEntry entry = new(
            DateTimeOffset.UnixEpoch.AddHours(1),
            "XX2TEST",
            7.030m,
            "CW",
            "579",
            "599");

        client.PublishLoggedQso(entry);
        client.PublishLoggedQso(entry);
        await WaitUntilAsync(() => viewModel.Entries.Count == 2);

        Assert.Equal(2, viewModel.Entries.Count);
        Assert.Contains("XX2TEST", viewModel.Entries[0], StringComparison.Ordinal);
        Assert.Contains("Всего QSO: 2", viewModel.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenLogbookMergesLiveQsoArrivingDuringStaleSnapshot()
    {
        using RussianTextScope language = new();
        FakeAgentClient client = new() { PauseLogbookSnapshot = true };
        using LogbookWindowViewModel viewModel = new(client);
        Task load = viewModel.LoadAsync();
        await client.LogbookSnapshotStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        AgentLogbookEntry live = new(
            DateTimeOffset.UnixEpoch.AddHours(2),
            "XX2TEST",
            7.030m,
            "CW",
            "579",
            "599");

        client.PublishLoggedQso(live);
        await WaitUntilAsync(() => viewModel.Entries.Count == 1);
        client.ReleaseLogbookSnapshot();
        await load;

        Assert.Equal(2, viewModel.Entries.Count);
        Assert.Single(
            viewModel.Entries,
            item => item.Contains("XX2TEST", StringComparison.Ordinal));
        Assert.Contains("Всего QSO: 2", viewModel.Summary, StringComparison.Ordinal);
        Assert.Contains("Показано: 2", viewModel.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MainWindowRefreshMergesLiveQsoArrivingDuringStaleSnapshot()
    {
        FakeAgentClient client = new();
        using MainWindowViewModel viewModel = new(client);
        await viewModel.InitializeAsync();
        client.PauseLogbookSnapshot = true;
        Task refresh = viewModel.RefreshAsync();
        await client.LogbookSnapshotStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        AgentLogbookEntry live = new(
            DateTimeOffset.UnixEpoch.AddHours(2),
            "XX2TEST",
            7.030m,
            "CW",
            "579",
            "599");

        client.PublishLoggedQso(live);
        await WaitUntilAsync(() =>
            viewModel.QsoLogSummary.Contains("2 QSO", StringComparison.Ordinal));
        client.ReleaseLogbookSnapshot();
        await refresh;

        Assert.Contains("2 QSO", viewModel.QsoLogSummary, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SettingsWindowRunsMetadataOnlyOfflineAiCheck()
    {
        using RussianTextScope language = new();
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-desktop-ai-{Guid.NewGuid():N}");
        try
        {
            using SettingsWindowViewModel viewModel = new(
                new FakeAgentClient(),
                aiSettingsStore: new AiProviderSettingsStore(Path.Combine(directory, "ai.json")),
                aiCredentialStore: new FakeAiCredentialStore());

            await viewModel.LoadAsync();
            await viewModel.RunAiDryRunAsync();

            Assert.Equal("offline-deterministic", viewModel.AiProviderId);
            Assert.Contains(UiText.Get("PolicyAllowed"), viewModel.AiDryRunSummary, StringComparison.Ordinal);
            Assert.Contains(UiText.Get("StateFalse"), viewModel.AiDryRunSummary, StringComparison.Ordinal);
            Assert.Contains("Передача выключена", viewModel.AiDryRunSummary, StringComparison.Ordinal);
            Assert.Contains("полей профиля - 0", viewModel.AiDryRunSummary, StringComparison.Ordinal);
            Assert.DoesNotContain("False", viewModel.AiDryRunSummary, StringComparison.Ordinal);
            Assert.DoesNotContain("XX0TEST", viewModel.AiDryRunSummary, StringComparison.Ordinal);
            Assert.DoesNotContain("XX1TEST", viewModel.AiDryRunSummary, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SettingsSavePersistsWorkedBeforeWindowAsOperatingPreference()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-worked-setting-{Guid.NewGuid():N}");
        try
        {
            DesktopOperatingPreferencesStore operatingStore = new(
                Path.Combine(directory, "operating.json"));
            using SettingsWindowViewModel viewModel = new(
                new FakeAgentClient(),
                aiSettingsStore: new AiProviderSettingsStore(
                    Path.Combine(directory, "ai.json")),
                aiCredentialStore: new FakeAiCredentialStore(),
                operatingPreferencesStore: operatingStore);
            await viewModel.LoadAsync();
            viewModel.WorkedBeforeWindowHoursText = "72";
            viewModel.RobotExchangeTimeoutSecondsText = "45";
            viewModel.RobotClosingTimeoutSecondsText = "35";
            viewModel.RobotMaximumPhaseRetriesText = "3";
            viewModel.RobotCooldownSecondsText = "20";

            bool saved = await viewModel.SaveAllAsync();

            Assert.True(saved);
            DesktopOperatingPreferences preferences = await operatingStore.LoadAsync();
            Assert.Equal(72, preferences.WorkedBeforeWindowHours);
            Assert.Equal(45, preferences.RobotExchangeTimeoutSeconds);
            Assert.Equal(35, preferences.RobotClosingTimeoutSeconds);
            Assert.Equal(3, preferences.RobotMaximumPhaseRetries);
            Assert.Equal(20, preferences.RobotCooldownSeconds);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void SettingsWindowExplainsYandexModelAndEffectiveEndpoint()
    {
        using RussianTextScope language = new();
        using SettingsWindowViewModel viewModel = new(
            new FakeAgentClient(),
            aiCredentialStore: new FakeAiCredentialStore())
        {
            AiProviderId = "yandex"
        };

        Assert.Contains(
            "gpt://<folder-id>/yandexgpt-lite",
            viewModel.AiModelFormatHint,
            StringComparison.Ordinal);
        Assert.Equal(
            "Фактический запрос генерации: " +
            "https://ai.api.cloud.yandex.net/v1/responses",
            viewModel.AiEffectiveEndpointSummary);
        Assert.True(viewModel.IsAiEndpointReadOnly);
        Assert.False(viewModel.IsGigaChatProvider);

        viewModel.AiProviderId = "gigachat";

        Assert.True(viewModel.IsGigaChatProvider);
    }

    [Fact]
    public async Task SettingsWindowSavesSeparateAiPreviewAndRobotGates()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-desktop-ai-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "ai.json");
        try
        {
            AiProviderSettingsStore store = new(path);
            FakeAiCredentialStore credentials = new();
            using SettingsWindowViewModel viewModel = new(
                new FakeAgentClient(),
                aiSettingsStore: store,
                aiCredentialStore: credentials)
            {
                AiProviderId = "openai",
                AiModel = "future-model",
                AiMaximumHistoryTurnsText = "8",
                AiPreviewEnabled = true,
                AiRobotEnabled = true,
                AiShareName = true,
                AiShareLocator = true
            };
            viewModel.SetPendingAiApiKey("synthetic-secret-value");

            await viewModel.SaveAiAsync();
            AiProviderSettings settings = await store.LoadAsync();

            Assert.True(settings.Enabled);
            Assert.Equal("openai", settings.ProviderId);
            Assert.Equal("provider.openai", settings.CredentialId);
            Assert.Equal("synthetic-secret-value", credentials.Read("provider.openai"));
            Assert.Equal(8, settings.MaximumHistoryTurns);
            Assert.True(settings.PreviewEnabled);
            Assert.True(settings.ShareName);
            Assert.True(settings.ShareLocator);
            Assert.False(settings.ShareQth);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SettingsWindowTestsCloudAdapterWithSyntheticRequestAndNoTx()
    {
        using RussianTextScope language = new();
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-desktop-ai-{Guid.NewGuid():N}");
        try
        {
            FakeAiCredentialStore credentials = new();
            credentials.Save("provider.openai", "synthetic-secret-value");
            AiConversationProviderFactory factory = new(
                () => new SyntheticAiTransport(
                    """
                    {"choices":[{"message":{"content":"TNX FER TEST"}}]}
                    """));
            using SettingsWindowViewModel viewModel = new(
                new FakeAgentClient(),
                aiSettingsStore: new AiProviderSettingsStore(Path.Combine(directory, "ai.json")),
                aiCredentialStore: credentials,
                aiConnectionTester: new AiProviderConnectionTester(factory))
            {
                AiProviderId = "openai",
                AiModel = "synthetic-model"
            };

            await viewModel.TestAiConnectionAsync();

            Assert.Contains("OpenAI: подключение работает", viewModel.AiConnectionSummary, StringComparison.Ordinal);
            Assert.Contains("TX не использовался", viewModel.AiConnectionSummary, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-secret-value", viewModel.AiConnectionSummary, StringComparison.Ordinal);
            Assert.DoesNotContain("TNX FER TEST", viewModel.AiConnectionSummary, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5));
        while (!condition())
        {
            await Task.Delay(10, timeout.Token);
        }
    }

    private static void AssertActiveTransmitVisualization(
        MainWindowViewModel viewModel,
        string expectedText)
    {
        Assert.True(viewModel.IsTransmitLiveActive);
        Assert.Equal(
            expectedText,
            viewModel.TransmitTextCompleted +
            viewModel.TransmitTextCurrent +
            viewModel.TransmitTextPending);
        Assert.False(string.IsNullOrWhiteSpace(
            viewModel.TransmitMorseCompleted +
            viewModel.TransmitMorseCurrent +
            viewModel.TransmitMorsePending));
        Assert.InRange(viewModel.TransmitProgressPercent, 0.0, 99.9);
    }

    private static void AssertCompletedTransmitVisualization(
        MainWindowViewModel viewModel,
        string expectedText)
    {
        Assert.False(viewModel.IsTransmitLiveActive);
        Assert.Equal(100, viewModel.TransmitProgressPercent);
        Assert.Equal(expectedText, viewModel.TransmitTextCompleted);
        Assert.Equal(string.Empty, viewModel.TransmitTextCurrent);
        Assert.Equal(string.Empty, viewModel.TransmitTextPending);
        Assert.False(string.IsNullOrWhiteSpace(viewModel.TransmitMorseCompleted));
        Assert.Equal(string.Empty, viewModel.TransmitMorseCurrent);
        Assert.Equal(string.Empty, viewModel.TransmitMorsePending);
        Assert.Contains("RX", viewModel.TransmitLiveState, StringComparison.Ordinal);
    }

    private sealed class InlineSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) => callback(state);
    }

    private sealed class FakeAiCredentialStore : IAiCredentialStore
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public int SaveCount { get; private set; }

        public void Save(string credentialId, string secret)
        {
            SaveCount++;
            _values[credentialId] = secret;
        }

        public string? Read(string credentialId) =>
            _values.TryGetValue(credentialId, out string? secret) ? secret : null;

        public bool Exists(string credentialId) => _values.ContainsKey(credentialId);

        public void Delete(string credentialId) => _values.Remove(credentialId);
    }

    private sealed class SyntheticAiTransport(string responseJson) : IAiHttpTransport
    {
        public Task<JsonDocument> SendJsonAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal("https://api.openai.com/v1/chat/completions", request.RequestUri?.AbsoluteUri);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("synthetic-secret-value", request.Headers.Authorization?.Parameter);
            return Task.FromResult(JsonDocument.Parse(responseJson));
        }
    }

    private sealed class FakeAgentClient : IAgentApiClient, IAgentStationSessionClient
    {
        private readonly Channel<AgentEvent> _events = Channel.CreateUnbounded<AgentEvent>();
        private AgentStatusResponse _status = CreateStatus();
        private long _eventSequence = 1;

        public bool SessionEnabled { get; init; }
        public bool FailLeaseRelease { get; init; }
        public bool RejectLease { get; init; }
        public bool? ReceptionAfterManualSend { get; init; }
        public bool IsTraining { get; init; }
        public int SessionStartCalls { get; private set; }
        public int SessionPauseCalls { get; private set; }
        public int SessionUpdateCalls { get; private set; }
        public UpdateStationSessionRequest? LastSessionUpdateRequest { get; private set; }
        public int SessionRecoveryCalls { get; private set; }
        public DateTimeOffset StartedAtUtc { get; set; } = DateTimeOffset.UnixEpoch;
        public StationSessionSnapshot Session { get; set; } = new("synthetic-station", 1, AgentRunMode.Manual,
            StationSessionRunState.Idle, QsoPhase.Listening.ToString(), "listening", null, "", null, null,
            null, null, false, [], []);

        public Task<StationSessionSnapshot> GetStationSessionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Session);

        public Task<StationSessionSnapshot> UpdateStationSessionAsync(string leaseToken,
            UpdateStationSessionRequest request, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Session.Revision, request.ExpectedRevision);
            SessionUpdateCalls++;
            LastSessionUpdateRequest = request;
            Session = Session with
            {
                Revision = Session.Revision + 1,
                Mode = request.Mode,
                DraftText = request.PrepareCq ? "CQ CQ DE XX0TEST XX0TEST K" : request.DraftText ?? Session.DraftText,
                Phase = request.PrepareCq ? QsoPhase.AwaitingCqTransmissionConfirmation.ToString() : Session.Phase,
                Automation = request.Automation ?? Session.Automation
            };
            return Task.FromResult(Session);
        }

        public Task<StationSessionSnapshot> StartStationSessionAsync(string leaseToken,
            StartStationSessionRequest request, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Session.Revision, request.ExpectedRevision);
            Assert.True(request.ConfirmAutomaticTransmit);
            SessionStartCalls++;
            Session = Session with
            {
                Revision = Session.Revision + 1,
                Mode = request.Mode,
                RunState = StationSessionRunState.Running,
                Automation = request.Settings
            };
            _status = _status with { OperatorLease = new("Synthetic station robot", DateTimeOffset.UtcNow.AddMinutes(2)) };
            return Task.FromResult(Session);
        }

        public Task<StationSessionSnapshot> PauseStationSessionAsync(PauseStationSessionRequest request,
            CancellationToken cancellationToken = default)
        {
            SessionPauseCalls++;
            Session = Session with { Revision = Session.Revision + 1, RunState = StationSessionRunState.Paused };
            _status = _status with { OperatorLease = null };
            return Task.FromResult(Session);
        }

        public Task<StationSessionSnapshot> RecoverStationSessionAsync(string leaseToken,
            RecoverStationSessionRequest request, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Session.Revision, request.ExpectedRevision);
            SessionRecoveryCalls++;
            Session = Session with
            {
                Revision = Session.Revision + 1,
                RunState = StationSessionRunState.Paused,
                Mode = AgentRunMode.Manual,
                ErrorCode = null,
                DraftText = "",
                History = [],
                Expectations = []
            };
            return Task.FromResult(Session);
        }

        public bool PublishDecodedEvent { get; init; }

        public string DecodedText { get; init; } = "XX0TEST";

        public bool FailAudioStart { get; init; }

        public bool HangManualCwSend { get; init; }

        public bool PauseManualCwSend { get; init; }

        public bool PauseHealthCheck { get; init; }

        public bool PauseLogbookSnapshot { get; set; }

        public bool AutoApproveHandoffClaim { get; init; }

        public string AccessRole { get; init; } = "Robot";

        public string RadioModelId { get; init; } = "icom-ic7100";
        public string? CwAudioOutputName { get; init; }

        public DateTimeOffset LogbookStartedAtUtc { get; init; } =
            DateTimeOffset.UnixEpoch;

        public WorkedBeforeResponse? WorkedBeforeResult { get; init; }

        public int LeasesAcquired { get; private set; }

        public int LeasesReleased { get; private set; }

        public int LastLeaseDurationSeconds { get; private set; }

        public int StopCalls { get; private set; }

        public int SendCalls { get; private set; }
        public int ConnectCalls { get; private set; }

        public int AudioStartCalls { get; private set; }

        public int AudioStopCalls { get; private set; }

        public int ReceiveStartCalls { get; private set; }

        public int HandoffsRequested { get; private set; }

        public int HandoffsApproved { get; private set; }

        public int HandoffsDenied { get; private set; }

        public int EventWatchStarts { get; private set; }

        public TaskCompletionSource LogbookSnapshotStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private TaskCompletionSource LogbookSnapshotRelease { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private OperatorHandoffSummary? _handoff;

        private OperatorLeaseResponse? _handoffLease;

        public ConfigureReceiveRequest? Configuration { get; private set; }

        public UpdateOperatorProfileRequest? LastOperatorRequest { get; private set; }

        public SendCwRequest? LastSendRequest { get; private set; }

        public AppendQsoLogRequest? LastQsoLogRequest { get; private set; }

        public int AppendQsoLogCalls { get; private set; }

        public UpdateTransmitBandsRequest? LastTransmitBandsRequest { get; private set; }

        public UpdateHardwareProfileRequest? LastHardwareProfileRequest { get; private set; }

        private TaskCompletionSource ManualCwSendRelease { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource HealthCheckStarted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private TaskCompletionSource HealthCheckRelease { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AgentHealthResponse> GetHealthAsync(
            CancellationToken cancellationToken = default)
        {
            HealthCheckStarted.TrySetResult();
            if (PauseHealthCheck)
            {
                await HealthCheckRelease.Task.WaitAsync(cancellationToken);
            }

            return new AgentHealthResponse(
                AgentProtocol.Version,
                "1.0.0",
                "Healthy",
                StartedAtUtc,
                DateTimeOffset.UnixEpoch,
                AccessRole, SessionEnabled ? [AgentCapability.StationSession] : null);
        }

        public Task<AgentStatusResponse> GetStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_status);

        public bool HasOperatorProfile { get; init; } = true;
        public bool HardwareSaveTimesOut { get; init; }
        public int HardwareSaveCount { get; private set; }
        public int OperatorSaveCount { get; private set; }

        public Task<AgentSettingsResponse> GetSettingsAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new AgentSettingsResponse(
                    HasOperatorProfile ? new AgentOperatorProfile(
                        "XX0TEST",
                        "TESTOP",
                        "TESTVILLE",
                        "AA00AA",
                        "TESTLAND",
                        "SAMPLE CITY") : null,
                    new AgentHardwareSettings(
                        "Synthetic Radio",
                        "COM999",
                        19_200,
                        "Synthetic USB Audio",
                        HasSavedAudioInput: true,
                        ["20 m"],
                        [new AgentTransmitBandPowerLimit("20 m", 128)],
                        SupportsHumanizedCwTiming: true, CwAudioOutputDisplayName: CwAudioOutputName),
                    RadioModelId: RadioModelId, IsTraining: IsTraining));

        public Task<AgentHardwareDiscoveryResponse> GetHardwareDiscoveryAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new AgentHardwareDiscoveryResponse(
                    ["COM998", "COM999"],
                    [
                        new AgentAudioInputOption(
                            "synthetic-audio-primary",
                            "Synthetic USB Audio",
                            IsDefault: true),
                        new AgentAudioInputOption(
                            "synthetic-audio-secondary",
                            "Synthetic USB Audio 2",
                            IsDefault: false)
                    ],
                    "COM999",
                    19_200,
                    "synthetic-audio-primary"));

        public async Task<AgentLogbookResponse> GetLogbookAsync(
            int limit = 100,
            CancellationToken cancellationToken = default)
        {
            if (PauseLogbookSnapshot)
            {
                LogbookSnapshotStarted.TrySetResult();
                await LogbookSnapshotRelease.Task.WaitAsync(cancellationToken);
            }

            return new AgentLogbookResponse(
                1,
                [
                    new AgentLogbookEntry(
                        LogbookStartedAtUtc,
                        "XX1TEST",
                        14.060m,
                        "CW",
                        "599",
                        "579")
                ]);
        }

        public void ReleaseLogbookSnapshot() =>
            LogbookSnapshotRelease.TrySetResult();

        public Task<AgentLogbookEntry> AppendQsoLogAsync(
            string leaseToken,
            AppendQsoLogRequest request,
            CancellationToken cancellationToken = default)
        {
            AppendQsoLogCalls++;
            LastQsoLogRequest = request;
            return Task.FromResult(
                new AgentLogbookEntry(
                    request.StartedAtUtc,
                    request.Callsign,
                    request.FrequencyHz / 1_000_000m,
                    "CW",
                    request.RstSent,
                    request.RstReceived));
        }

        public Task<WorkedBeforeResponse> CheckWorkedBeforeAsync(
            CheckWorkedBeforeRequest request,
            string? leaseToken = null,
            CancellationToken cancellationToken = default) =>
            WorkedBeforeResult is null
                ? Task.FromException<WorkedBeforeResponse>(new NotSupportedException())
                : Task.FromResult(WorkedBeforeResult);

        public Task<AgentDiagnosticsResponse> GetDiagnosticsAsync(
            int limit = 20,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new AgentDiagnosticsResponse(
                    [
                        new AgentDiagnosticFile(
                            "cwcopilot-agent-synthetic.log",
                            1024,
                            DateTimeOffset.UnixEpoch)
                    ]));

        public Task<AgentOperatorProfile> UpdateOperatorProfileAsync(
            string leaseToken,
            UpdateOperatorProfileRequest request,
            CancellationToken cancellationToken = default)
        {
            LastOperatorRequest = request;
            OperatorSaveCount++;
            return Task.FromResult(
                new AgentOperatorProfile(
                    request.Callsign,
                    request.Name,
                    request.Qth,
                    request.Locator,
                    request.Country,
                    request.City));
        }

        public Task<AgentHardwareSettings> UpdateTransmitBandsAsync(
            string leaseToken,
            UpdateTransmitBandsRequest request,
            CancellationToken cancellationToken = default)
        {
            LastTransmitBandsRequest = request;
            UpdateHardwareProfileRequest? profile = LastHardwareProfileRequest;
            return Task.FromResult(
                new AgentHardwareSettings(
                    "Synthetic Radio",
                    profile?.PortName ?? "COM999",
                    profile?.BaudRate ?? 19_200,
                    profile?.AudioInputId == "synthetic-audio-secondary"
                        ? "Synthetic USB Audio 2"
                        : "Synthetic USB Audio",
                    HasSavedAudioInput: true,
                    request.BandNames,
                    request.PowerLimits));
        }

        public Task<AgentHardwareSettings> UpdateHardwareProfileAsync(
            string leaseToken,
            UpdateHardwareProfileRequest request,
            CancellationToken cancellationToken = default)
        {
            if (HardwareSaveTimesOut)
            {
                throw new TaskCanceledException();
            }
            LastHardwareProfileRequest = request;
            HardwareSaveCount++;
            string audioName = request.AudioInputId == "synthetic-audio-secondary"
                ? "Synthetic USB Audio 2"
                : "Synthetic USB Audio";
            return Task.FromResult(
                new AgentHardwareSettings(
                    "Synthetic Radio",
                    request.PortName,
                    request.BaudRate,
                    audioName,
                    HasSavedAudioInput: true,
                    ["20 m"]));
        }

        public Task<StopResponse> StopAsync(CancellationToken cancellationToken = default)
        {
            StopCalls++;
            _status = _status with
            {
                Activity = AgentActivity.Idle,
                Audio = _status.Audio with { IsMonitoring = false }
            };
            return Task.FromResult(new StopResponse(true, _status.Revision + 1, DateTimeOffset.UnixEpoch));
        }

        public Task<QsoRobotArmStatus> GetQsoRobotArmStatusAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new QsoRobotArmStatus(
                    CapabilityEnabled: SessionEnabled,
                    IsArmed: false,
                    ExpiresAtUtc: null,
                    FrequencyHz: null,
                    RfPowerLevel: null,
                    WordsPerMinute: null,
                    RemainingMessages: 0));

        public Task<QsoRobotArmStatus> ArmQsoRobotAsync(
            string leaseToken,
            QsoRobotArmRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<QsoRobotArmStatus> DisarmQsoRobotAsync(
            string leaseToken,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<OperatorLeaseResponse> AcquireLeaseAsync(
            AcquireOperatorLeaseRequest request,
            CancellationToken cancellationToken = default)
        {
            LeasesAcquired++;
            if (RejectLease) throw new HttpRequestException("Synthetic station already has an operator.", null, System.Net.HttpStatusCode.Conflict);
            LastLeaseDurationSeconds = request.RequestedDurationSeconds;
            OperatorLeaseResponse lease = new(
                "synthetic-secret-token",
                request.ClientName,
                DateTimeOffset.UtcNow.AddSeconds(request.RequestedDurationSeconds));
            _status = _status with
            {
                OperatorLease = new OperatorLeaseSummary(lease.ClientName, lease.ExpiresAtUtc)
            };
            return Task.FromResult(lease);
        }

        public Task<OperatorLeaseResponse> RenewLeaseAsync(
            string leaseToken,
            RenewOperatorLeaseRequest request,
            CancellationToken cancellationToken = default)
        {
            string clientName = _status.OperatorLease?.ClientName ?? "Synthetic GUI";
            OperatorLeaseResponse lease = new(
                leaseToken,
                clientName,
                DateTimeOffset.UtcNow.AddSeconds(request.RequestedDurationSeconds));
            _status = _status with
            {
                OperatorLease = new OperatorLeaseSummary(lease.ClientName, lease.ExpiresAtUtc)
            };
            return Task.FromResult(lease);
        }

        public Task ReleaseLeaseAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            LeasesReleased++;
            _status = _status with { OperatorLease = null };
            if (FailLeaseRelease) throw new HttpRequestException("Synthetic connection loss after transmission.");
            return Task.CompletedTask;
        }

        public Task<OperatorHandoffSummary?> GetOperatorHandoffAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_handoff);

        public Task<OperatorHandoffTicket> RequestOperatorHandoffAsync(
            RequestOperatorHandoffRequest request,
            CancellationToken cancellationToken = default)
        {
            HandoffsRequested++;
            _handoff = CreateHandoff(request.ClientName, OperatorHandoffState.Pending);
            if (AutoApproveHandoffClaim)
            {
                _handoff = _handoff with { State = OperatorHandoffState.Approved };
                _handoffLease = new OperatorLeaseResponse(
                    "synthetic-handoff-lease-token",
                    request.ClientName,
                    DateTimeOffset.UtcNow.AddSeconds(request.RequestedDurationSeconds));
                _status = _status with
                {
                    OperatorLease = new OperatorLeaseSummary(
                        _handoffLease.ClientName,
                        _handoffLease.ExpiresAtUtc)
                };
            }

            return Task.FromResult(new OperatorHandoffTicket(
                "synthetic-handoff-claim-token",
                _handoff));
        }

        public Task<OperatorHandoffSummary> ApproveOperatorHandoffAsync(
            string leaseToken,
            ResolveOperatorHandoffRequest request,
            CancellationToken cancellationToken = default)
        {
            HandoffsApproved++;
            _handoff = (_handoff ?? CreateHandoff("Synthetic Requester", OperatorHandoffState.Pending))
                with
            { State = OperatorHandoffState.Approved };
            _handoffLease = new OperatorLeaseResponse(
                "synthetic-handoff-lease-token",
                _handoff.RequesterClientName,
                DateTimeOffset.UtcNow.AddMinutes(2));
            _status = _status with
            {
                Activity = AgentActivity.Idle,
                Audio = _status.Audio with { IsMonitoring = false },
                OperatorLease = new OperatorLeaseSummary(
                    _handoffLease.ClientName,
                    _handoffLease.ExpiresAtUtc)
            };
            return Task.FromResult(_handoff);
        }

        public Task<OperatorHandoffSummary> DenyOperatorHandoffAsync(
            string leaseToken,
            ResolveOperatorHandoffRequest request,
            CancellationToken cancellationToken = default)
        {
            HandoffsDenied++;
            _handoff = (_handoff ?? CreateHandoff("Synthetic Requester", OperatorHandoffState.Pending))
                with
            { State = OperatorHandoffState.Denied };
            return Task.FromResult(_handoff);
        }

        public Task<OperatorHandoffClaimResponse> ClaimOperatorHandoffAsync(
            string claimToken,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                new OperatorHandoffClaimResponse(
                    _handoff?.State ?? OperatorHandoffState.Expired,
                    _handoff?.State == OperatorHandoffState.Approved ? _handoffLease : null));

        public Task<AgentStatusResponse> ConnectRadioAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            ConnectCalls++;
            _status = _status with
            {
                Radio = _status.Radio with
                {
                    ConnectionState = AgentDeviceConnectionState.Connected,
                    FrequencyHz = 14_074_000,
                    Mode = "Usb"
                }
            };
            return Task.FromResult(_status);
        }

        public Task<AgentStatusResponse> RefreshRadioAsync(
            string leaseToken,
            CancellationToken cancellationToken = default) => Task.FromResult(_status);

        public Task<AgentStatusResponse> StartReceiveAsync(
            ConfigureReceiveRequest request,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReceiveStartCalls++;
            if (_status.OperatorLease is not null)
            {
                if (_status.Audio.IsMonitoring) return Task.FromResult(_status);
                throw new HttpRequestException("Synthetic conflict", null, System.Net.HttpStatusCode.Conflict);
            }
            if (_status.Audio.IsMonitoring)
            {
                AudioStopCalls++;
            }

            Configuration = request;
            AudioStartCalls++;
            if (FailAudioStart)
            {
                throw new InvalidOperationException("Synthetic audio start failure.");
            }

            _status = _status with
            {
                Activity = AgentActivity.Receiving,
                Radio = _status.Radio with
                {
                    ConnectionState = AgentDeviceConnectionState.Connected,
                    FrequencyHz = request.FrequencyHz,
                    Mode = request.Mode.ToString()
                },
                Audio = _status.Audio with
                {
                    ConnectionState = AgentDeviceConnectionState.Connected,
                    IsMonitoring = true,
                    SignalRmsDbfs = -24,
                    SignalPeakDbfs = -12
                }
            };
            return Task.FromResult(_status);
        }

        public Task<AgentStatusResponse> ConfigureReceiveAsync(
            string leaseToken,
            ConfigureReceiveRequest request,
            CancellationToken cancellationToken = default)
        {
            Configuration = request;
            _status = _status with
            {
                Radio = _status.Radio with
                {
                    ConnectionState = AgentDeviceConnectionState.Connected,
                    FrequencyHz = request.FrequencyHz,
                    Mode = request.Mode.ToString()
                }
            };
            return Task.FromResult(_status);
        }

        public Task<AgentStatusResponse> DisconnectRadioAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            _status = _status with
            {
                Radio = _status.Radio with
                {
                    ConnectionState = AgentDeviceConnectionState.Disconnected,
                    FrequencyHz = null,
                    Mode = null
                }
            };
            return Task.FromResult(_status);
        }

        public async Task<SendCwResponse> SendCwAsync(
            string leaseToken,
            SendCwRequest request,
            CancellationToken cancellationToken = default)
        {
            SendCalls++;
            LastSendRequest = request;
            if (PauseManualCwSend)
            {
                PublishEvent(
                    AgentEventType.CwTransmitStarted,
                    "Synthetic physical CW transmit started.");
                await ManualCwSendRelease.Task.WaitAsync(cancellationToken);
            }
            if (HangManualCwSend)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }

            return new SendCwResponse(
                Accepted: true,
                request.Text.Length,
                request.WordsPerMinute,
                RadioStateRestored: true,
                DateTimeOffset.UnixEpoch,
                ReceptionReady: ReceptionAfterManualSend);
        }

        public void ReleaseManualCwSend() => ManualCwSendRelease.TrySetResult();

        public Task<SendCwResponse> SendQsoRobotCwAsync(
            string leaseToken,
            SendCwRequest request,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<AgentStatusResponse> StartAudioMonitorAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            AudioStartCalls++;
            if (FailAudioStart)
            {
                throw new InvalidOperationException("Synthetic audio start failure.");
            }

            _status = _status with
            {
                Activity = AgentActivity.Receiving,
                Audio = _status.Audio with
                {
                    ConnectionState = AgentDeviceConnectionState.Connected,
                    IsMonitoring = true,
                    SignalRmsDbfs = -24,
                    SignalPeakDbfs = -12
                }
            };
            return Task.FromResult(_status);
        }

        public Task<AgentStatusResponse> StopAudioMonitorAsync(
            string leaseToken,
            CancellationToken cancellationToken = default)
        {
            AudioStopCalls++;
            _status = _status with
            {
                Activity = AgentActivity.Idle,
                Audio = _status.Audio with
                {
                    ConnectionState = AgentDeviceConnectionState.Disconnected,
                    IsMonitoring = false
                }
            };
            return Task.FromResult(_status);
        }

        public async IAsyncEnumerable<AgentEvent> WatchEventsAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            EventWatchStarts++;
            if (PublishDecodedEvent)
            {
                yield return new AgentEvent(
                    1,
                    DateTimeOffset.UnixEpoch,
                    AgentEventType.CwDecoded,
                    "Synthetic decoded event",
                    2,
                    new AgentDecodedCwMessage(
                        DecodedText,
                        700,
                        18,
                        20,
                        RadioFrequencyHz: 14_063_000));
            }

            await foreach (AgentEvent agentEvent in _events.Reader.ReadAllAsync(cancellationToken))
            {
                yield return agentEvent;
            }
        }

        public void PublishDecoded(string text)
        {
            long sequence = Interlocked.Increment(ref _eventSequence);
            if (!_events.Writer.TryWrite(
                    new AgentEvent(
                        sequence,
                        DateTimeOffset.UnixEpoch.AddSeconds(sequence),
                        AgentEventType.CwDecoded,
                        "Synthetic decoded event",
                        2,
                        new AgentDecodedCwMessage(text, 700, 18, 20))))
            {
                throw new InvalidOperationException("Synthetic event channel is closed.");
            }
        }

        public void PublishUncertain(string text, bool legacyPayload)
        {
            long sequence = Interlocked.Increment(ref _eventSequence);
            AgentDecodedCwMessage message = new(text, 700, 18, 5, Confidence: 0.3);
            AgentEvent value = new(sequence, DateTimeOffset.UnixEpoch.AddSeconds(sequence),
                AgentEventType.Warning, "Synthetic uncertain reception", 2,
                DecodedCw: legacyPayload ? message : null, UncertainCw: legacyPayload ? null : message);
            if (!_events.Writer.TryWrite(value)) throw new InvalidOperationException("Synthetic event channel is closed.");
        }

        public void PublishEvent(AgentEventType type, string message)
        {
            long sequence = Interlocked.Increment(ref _eventSequence);
            if (!_events.Writer.TryWrite(
                    new AgentEvent(
                        sequence,
                        DateTimeOffset.UnixEpoch.AddSeconds(sequence),
                        type,
                        message,
                        2)))
            {
                throw new InvalidOperationException("Synthetic event channel is closed.");
            }
        }

        public void PublishLoggedQso(AgentLogbookEntry entry)
        {
            long sequence = Interlocked.Increment(ref _eventSequence);
            if (!_events.Writer.TryWrite(
                    new AgentEvent(
                        sequence,
                        DateTimeOffset.UnixEpoch.AddSeconds(sequence),
                        AgentEventType.QsoLogged,
                        "Synthetic QSO log event",
                        2,
                        LoggedQso: entry)))
            {
                throw new InvalidOperationException("Synthetic event channel is closed.");
            }
        }

        public void SetStationFrequency(long hz, long revision) =>
            _status = _status with { Radio = _status.Radio with { FrequencyHz = hz }, Revision = revision };

        public void ClearObservedLease() => _status = _status with { OperatorLease = null };

        public void SetObservedLease(string clientName)
        {
            _status = _status with
            {
                OperatorLease = new OperatorLeaseSummary(
                    clientName,
                    DateTimeOffset.UtcNow.AddMinutes(2))
            };
        }

        public void SetPendingHandoff(string requesterClientName) =>
            _handoff = CreateHandoff(requesterClientName, OperatorHandoffState.Pending);

        public void PublishHandoffRequested()
        {
            long sequence = Interlocked.Increment(ref _eventSequence);
            if (!_events.Writer.TryWrite(
                    new AgentEvent(
                        sequence,
                        DateTimeOffset.UnixEpoch.AddSeconds(sequence),
                        AgentEventType.OperatorHandoffRequested,
                        "Synthetic handoff request",
                        2)))
            {
                throw new InvalidOperationException("Synthetic event channel is closed.");
            }
        }

        private static OperatorHandoffSummary CreateHandoff(
            string requesterClientName,
            OperatorHandoffState state) =>
            new(
                "synthetic-handoff-request-id",
                requesterClientName,
                DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow.AddMinutes(1),
                state);

        private static AgentStatusResponse CreateStatus() => new(
            AgentProtocol.Version,
            1,
            DateTimeOffset.UnixEpoch,
            AgentRunMode.Manual,
            AgentActivity.Idle,
            new AgentRadioStatus(
                "Synthetic Radio",
                AgentDeviceConnectionState.Disconnected,
                FrequencyHz: null,
                Mode: null,
                IsTransmitting: false,
                TransmitInterlockEnabled: true,
                LastError: null),
            new AgentAudioStatus(
                AgentDeviceConnectionState.Disconnected,
                "Synthetic USB Audio",
                IsMonitoring: false,
                LastError: null),
            OperatorLease: null);
    }
}
