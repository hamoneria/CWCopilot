using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows.Input;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private const string ConnectionDraftOwner = "@client-before-connection";
    private readonly PendingSessionDraftStore? _pendingSessionDraftStore;
    private PendingSessionDraft? _connectionDraft;
    private Task? _connectionDraftWriteTask;
    private Task? _connectionDraftLoadTask;
    private int _connectionDraftVersion;
    private PendingSessionDraft? _savedSessionDraft;
    private IReadOnlyList<PendingSessionDraft> _savedSessionDrafts = [];
    private PendingSessionDraft? _serverDraftIdentity;
    private Task? _draftPreservationTask;
    private string? _loadedDraftOwner;
    private int _draftLoadVersion;
    public bool HasSavedSessionDraft => _savedSessionDraft is not null;
    public string SavedSessionDraftText => _savedSessionDraft?.Text ?? string.Empty;
    public IReadOnlyList<PendingSessionDraft> SavedSessionDrafts => _savedSessionDrafts;
    public bool HasSeveralSavedDrafts => _savedSessionDrafts.Count > 1;
    public PendingSessionDraft? SelectedSavedSessionDraft
    {
        get => _savedSessionDraft;
        set
        {
            if (value is not null && _savedSessionDrafts.Contains(value) && value != _savedSessionDraft)
                SelectSavedSessionDraft(value);
        }
    }
    public ICommand RestoreSavedSessionDraftCommand { get; }
    public ICommand DiscardSavedSessionDraftCommand { get; }

    internal Task LoadConnectionDraftAsync() => _connectionDraftLoadTask ??= LoadConnectionDraftCoreAsync();

    private async Task LoadConnectionDraftCoreAsync()
    {
        if (_pendingSessionDraftStore is null || _readOnlyObserver) return;
        int version = _connectionDraftVersion;
        try
        {
            IReadOnlyList<PendingSessionDraft> drafts = await _pendingSessionDraftStore
                .LoadForOwnerAsync(ConnectionDraftOwner, "", _lifetimeToken).ConfigureAwait(true);
            if (_disposed || _closeRequested) return;
            if (version == _connectionDraftVersion && _connectionDraft is null && drafts.Count > 0)
            {
                _connectionDraft = drafts[0];
                _applyingStationSession = true;
                try { TransmitText = _connectionDraft.Text; }
                finally { _applyingStationSession = false; }
            }
            var combined = (_connectionDraft is null ? drafts : new[] { _connectionDraft }.Concat(drafts))
                .Concat(_savedSessionDrafts).DistinctBy(static item => item.DraftId).ToArray();
            ReplaceSavedSessionDrafts(combined, _connectionDraft ?? combined.FirstOrDefault());
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { StatusMessage = UiText.Get("ServerSessionDraftUnsaved"); }
    }

    private bool PreserveConnectionDraftEdit()
    {
        if (_connectionDraft is null && (_stationSession is not null || IsAgentOnline)) return false;
        ++_connectionDraftVersion;
        _connectionDraft = (_connectionDraft ?? new(ConnectionDraftOwner, "", "", Guid.NewGuid())) with { Text = TransmitText };
        PendingSessionDraft draft = _connectionDraft;
        ShowSavedSessionDraft(draft);
        if (_pendingSessionDraftStore is not null)
            _connectionDraftWriteTask = SaveConnectionDraftAsync(_connectionDraftWriteTask, draft);
        return true;
    }

    private async Task SaveConnectionDraftAsync(Task? previous, PendingSessionDraft draft)
    {
        if (previous is not null) await previous.ConfigureAwait(true);
        try { await _pendingSessionDraftStore!.SaveAsync(draft, CancellationToken.None).ConfigureAwait(true); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { StatusMessage = UiText.Get("ServerSessionDraftUnsaved"); }
    }

    private void ShowSavedSessionDraft(PendingSessionDraft? draft)
    {
        ReplaceSavedSessionDrafts(draft is null ? [] : [draft, .. _savedSessionDrafts.Where(item =>
            item.DraftId != draft.DraftId)], draft);
    }

    private void ReplaceSavedSessionDrafts(IReadOnlyList<PendingSessionDraft> drafts, PendingSessionDraft? selected)
    {
        _savedSessionDrafts = drafts;
        OnPropertyChanged(nameof(SavedSessionDrafts));
        OnPropertyChanged(nameof(HasSeveralSavedDrafts));
        SelectSavedSessionDraft(selected);
    }

    private void SelectSavedSessionDraft(PendingSessionDraft? draft)
    {
        _savedSessionDraft = draft;
        OnPropertyChanged(nameof(SelectedSavedSessionDraft));
        OnPropertyChanged(nameof(HasSavedSessionDraft));
        OnPropertyChanged(nameof(SavedSessionDraftText));
        NotifyStationSessionAvailability();
    }

    private async Task LoadSavedSessionDraftAsync(CancellationToken token)
    {
        if (_pendingSessionDraftStore is null || _stationSession is not { } session) return;
        string callsign = _operatorProfile?.Callsign ?? "";
        string owner = session.StationProfileId + "|" + callsign;
        if (_loadedDraftOwner == owner) return;
        _loadedDraftOwner = owner;
        int version = ++_draftLoadVersion;
        try
        {
            IReadOnlyList<PendingSessionDraft> drafts = await _pendingSessionDraftStore
                .LoadForOwnerAsync(session.StationProfileId, callsign, token).ConfigureAwait(true);
            List<PendingSessionDraft> recoverable = [];
            foreach (PendingSessionDraft draft in drafts)
            {
                if (_loadedDraftOwner != owner || version != _draftLoadVersion) return;
                if (!_serverDraftDirty && draft.Text == _stationSession?.DraftText)
                    await _pendingSessionDraftStore.RemoveAsync(draft, token).ConfigureAwait(true);
                else recoverable.Add(draft);
            }
            if (_loadedDraftOwner == owner && version == _draftLoadVersion)
            {
                PendingSessionDraft[] combined = recoverable.Concat(_savedSessionDrafts.Where(static item => item.StationProfileId == ConnectionDraftOwner))
                    .Concat(_connectionDraft is null ? [] : new[] { _connectionDraft }).DistinctBy(static item => item.DraftId).ToArray();
                ReplaceSavedSessionDrafts(combined, _connectionDraft ?? combined.FirstOrDefault());
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            if (_loadedDraftOwner == owner && version == _draftLoadVersion) _loadedDraftOwner = null;
            StatusMessage = UiText.Get("ServerSessionDraftUnsaved");
        }
    }

    private async Task<PendingSessionDraft?> PreserveSessionDraftAsync(string text, CancellationToken token)
    {
        if (_stationSession is not { } session) return null;
        PendingSessionDraft draft = (_serverDraftIdentity ??= new(session.StationProfileId, _operatorProfile?.Callsign ?? "", "", Guid.NewGuid()))
            with
        { Text = text };
        if (_pendingSessionDraftStore is not null)
            await _pendingSessionDraftStore.SaveAsync(draft, token).ConfigureAwait(true);
        return draft;
    }

    private async Task ForgetSessionDraftAsync(PendingSessionDraft? draft, CancellationToken token)
    {
        if (draft is null) return;
        if (_pendingSessionDraftStore is not null) await _pendingSessionDraftStore.RemoveAsync(draft, token).ConfigureAwait(true);
        if (_savedSessionDrafts.Contains(draft))
        {
            PendingSessionDraft[] remaining = _savedSessionDrafts.Where(item => item != draft).ToArray();
            ReplaceSavedSessionDrafts(remaining, _savedSessionDraft == draft ? remaining.FirstOrDefault() : _savedSessionDraft);
        }
    }

    private async Task RestoreSavedSessionDraftAsync()
    {
        if (_savedSessionDraft is not { } draft || !HasControl || ServerAutomationActive || _readOnlyObserver)
            return;
        _serverDraftSaveDelay?.Cancel();
        try { await _stationSessionMutation.WaitAsync(_lifetimeToken).ConfigureAwait(true); }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { return; }
        try
        {
            if (_serverDraftDirty && _serverDraftIdentity?.DraftId != draft.DraftId)
            {
                PendingSessionDraft? current = await PreserveSessionDraftAsync(TransmitText, _lifetimeToken).ConfigureAwait(true);
                if (current is not null) ShowSavedSessionDraft(current);
            }
            bool connectionDraft = draft.StationProfileId == ConnectionDraftOwner && draft.OperatorCallsign.Length == 0;
            if (!HasControl || ServerAutomationActive || _stationSession is not { } session ||
                !connectionDraft && (session.StationProfileId != draft.StationProfileId ||
                (_operatorProfile?.Callsign ?? "") != draft.OperatorCallsign)) return;
            if (connectionDraft)
            {
                int version = _connectionDraftVersion;
                if (_connectionDraftWriteTask is { } pendingWrite) await pendingWrite.ConfigureAwait(true);
                if (version != _connectionDraftVersion) return;
                PendingSessionDraft bound = draft with { StationProfileId = session.StationProfileId, OperatorCallsign = _operatorProfile?.Callsign ?? "" };
                if (_pendingSessionDraftStore is not null) await _pendingSessionDraftStore.SaveAsync(bound, _lifetimeToken).ConfigureAwait(true);
                if (version != _connectionDraftVersion) return;
                await ForgetSessionDraftAsync(draft, _lifetimeToken).ConfigureAwait(true);
                if (version != _connectionDraftVersion) return;
                if (_connectionDraft?.DraftId == draft.DraftId) _connectionDraft = null;
                draft = bound;
                ShowSavedSessionDraft(bound);
                if (!HasControl || ServerAutomationActive || _stationSession.StationProfileId != session.StationProfileId ||
                    (_operatorProfile?.Callsign ?? "") != bound.OperatorCallsign) return;
            }
            _applyingStationSession = true;
            try { TransmitText = draft.Text; }
            finally { _applyingStationSession = false; }
            SelectSavedSessionDraft(draft);
            _serverDraftDirty = false;
            ScheduleServerDraftSave(draft);
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { StatusMessage = UiText.Get("ServerSessionDraftUnsaved"); }
        finally { _stationSessionMutation.Release(); }
    }

    private async Task DiscardSavedSessionDraftAsync()
    {
        if (_savedSessionDraft is not { } draft) return;
        try { await _stationSessionMutation.WaitAsync(_lifetimeToken).ConfigureAwait(true); }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { return; }
        try
        {
            int version = _connectionDraftVersion;
            bool wasConnectionDraft = _connectionDraft?.DraftId == draft.DraftId;
            if (draft.StationProfileId == ConnectionDraftOwner && _connectionDraftWriteTask is { } pendingWrite)
                await pendingWrite.ConfigureAwait(true);
            if (wasConnectionDraft && version != _connectionDraftVersion) return;
            await ForgetSessionDraftAsync(draft, _lifetimeToken).ConfigureAwait(true);
            if (wasConnectionDraft && version != _connectionDraftVersion) return;
            if (wasConnectionDraft)
            {
                _connectionDraft = null;
                _applyingStationSession = true;
                try { TransmitText = _stationSession?.DraftText ?? string.Empty; }
                finally { _applyingStationSession = false; }
            }
            if (_serverDraftDirty && _serverDraftIdentity?.DraftId == draft.DraftId && TransmitText == draft.Text)
            {
                _serverDraftSaveDelay?.Cancel();
                _serverDraftDirty = false;
                _applyingStationSession = true;
                try { TransmitText = _stationSession?.DraftText ?? string.Empty; }
                finally { _applyingStationSession = false; }
            }
        }
        catch (OperationCanceledException) when (_lifetimeToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { StatusMessage = UiText.Get("ServerSessionDraftUnsaved"); }
        finally { _stationSessionMutation.Release(); }
    }

    private async Task FlushServerDraftOnCloseAsync()
    {
        if (_connectionDraftWriteTask is { } connectionWrite) await connectionWrite.ConfigureAwait(true);
        if (_draftPreservationTask is { } preservation) await preservation.ConfigureAwait(true);
        if (!SupportsStationSession || !_serverDraftDirty || _stationSession is not { } session) return;
        _serverDraftSaveDelay?.Cancel();
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(3));
        try
        {
            await _stationSessionMutation.WaitAsync(deadline.Token).ConfigureAwait(true);
            try
            {
                PendingSessionDraft? draft = await PreserveSessionDraftAsync(TransmitText, deadline.Token).ConfigureAwait(true);
                if (!HasControl || !IsAgentOnline || ServerAutomationActive) return;
                IAgentStationSessionClient client = (IAgentStationSessionClient)_agent;
                StationSessionSnapshot fresh = await client.GetStationSessionAsync(deadline.Token).ConfigureAwait(true);
                if (fresh.StationProfileId != session.StationProfileId || draft is not null &&
                    (draft.StationProfileId != fresh.StationProfileId || draft.OperatorCallsign != (_operatorProfile?.Callsign ?? "")) ||
                    fresh.DraftText != _serverDraftBaseline && fresh.DraftText != TransmitText) return;
                if (fresh.DraftText != TransmitText)
                    await client.UpdateStationSessionAsync(_controlLeaseToken!,
                        new(fresh.Revision, fresh.Mode, TransmitText), deadline.Token).ConfigureAwait(true);
                _serverDraftDirty = false;
                await ForgetSessionDraftAsync(draft, deadline.Token).ConfigureAwait(true);
            }
            finally { _stationSessionMutation.Release(); }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or HttpRequestException or JsonException or
            UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            _diagnosticLog?.Invoke(UiText.Get("SessionDraftCloseUnconfirmed"));
        }
    }

    private void PreserveDraftBeforeOwnerChange()
    {
        if (_serverDraftDirty && _serverDraftIdentity is { } identity && _pendingSessionDraftStore is not null)
        {
            Task saved = PreserveChangedOwnerAsync(identity with { Text = TransmitText });
            _draftPreservationTask = _draftPreservationTask is { IsCompleted: false } previous
                ? Task.WhenAll(previous, saved) : saved;
        }
        _serverDraftDirty = false;
        _serverDraftSaveDelay?.Cancel();
        _loadedDraftOwner = null;
        ++_draftLoadVersion;
        _serverDraftIdentity = null;
        ReplaceSavedSessionDrafts(_savedSessionDrafts.Where(static item => item.StationProfileId == ConnectionDraftOwner).ToArray(), _connectionDraft);
    }

    private async Task PreserveChangedOwnerAsync(PendingSessionDraft draft)
    {
        try { await _pendingSessionDraftStore!.SaveAsync(draft, CancellationToken.None).ConfigureAwait(true); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { StatusMessage = UiText.Get("ServerSessionDraftUnsaved"); }
    }
}
