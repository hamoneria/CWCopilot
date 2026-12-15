using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop.ViewModels;

public sealed class LogbookManagementViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IAgentApiClient _agent;
    private readonly IAgentLogbookClient? _management;
    private readonly bool _readOnly;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SynchronizationContext _context;
    private bool _disposed;
    private bool _busy;
    private bool _canEdit;
    private bool _editing;
    private int _page = 1;
    private int _pages = 1;
    private int _requestVersion;
    private string? _stationId;
    private string _search = string.Empty;
    private string _summary = UiText.Get("LogbookLoading");
    private string _notice = string.Empty;
    private LogbookRecord? _selected;
    private Task? _watchTask;

    public LogbookManagementViewModel(IAgentApiClient agent, bool readOnly = false)
    {
        _agent = agent;
        _management = agent as IAgentLogbookClient;
        _readOnly = readOnly;
        _context = SynchronizationContext.Current ?? new SynchronizationContext();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<LogbookRecord> Records { get; } = [];
    public ObservableCollection<LogbookBackup> Backups { get; } = [];
    public bool IsBusy { get => _busy; private set { _busy = value; Notify(); NotifyState(); } }
    public bool CanBrowse => !IsBusy && !IsEditing;
    public bool CanEdit => _canEdit && !IsBusy;
    public bool CanModifySelected => CanEdit && SelectedRecord is not null && !IsEditing;
    public bool CanTransfer => _management is not null && CanBrowse;
    public bool CanImport => CanEdit && !IsEditing;
    public bool CanPrevious => CanBrowse && _page > 1;
    public bool CanNext => CanBrowse && _page < _pages;
    public bool IsEditing { get => _editing; private set { _editing = value; Notify(); NotifyState(); } }
    public string SearchText { get => _search; set { _search = value; Notify(); } }
    public string Summary { get => _summary; private set { _summary = value; Notify(); } }
    public string Notice { get => _notice; private set { _notice = value; Notify(); } }
    public string PageSummary => UiText.Format("LogManagePage", _page, _pages);
    public LogbookRecord? SelectedRecord { get => _selected; set { _selected = value; Notify(); NotifyState(); } }
    public string EditCallsign { get; set; } = string.Empty;
    public string EditDateUtc { get; set; } = string.Empty;
    public string EditFrequency { get; set; } = string.Empty;
    public string EditMode { get; set; } = string.Empty;
    public string EditRstSent { get; set; } = string.Empty;
    public string EditRstReceived { get; set; } = string.Empty;
    public string EditComment { get; set; } = string.Empty;

    public async Task LoadAsync()
    {
        if (_disposed) return;
        _watchTask ??= WatchAsync(_lifetime.Token);
        await RunAsync(RefreshCoreAsync).ConfigureAwait(true);
    }

    public async Task SearchAsync()
    {
        if (!CanBrowse) return;
        _page = 1;
        await LoadAsync().ConfigureAwait(true);
    }

    public async Task MovePageAsync(int direction)
    {
        if (!CanBrowse) return;
        _page = Math.Clamp(_page + direction, 1, _pages);
        await LoadAsync().ConfigureAwait(true);
    }

    private async Task RefreshCoreAsync()
    {
        int requestVersion = ++_requestVersion;
        LogbookPage page;
        if (_management is not null)
            page = await _management.SearchLogbookAsync(SearchText, _page, 100, _lifetime.Token).ConfigureAwait(true);
        else
        {
            AgentLogbookResponse old = await _agent.GetLogbookAsync(500, _lifetime.Token).ConfigureAwait(true);
            page = new(old.TotalCount, old.Entries.Count, 1, 500, false, old.Entries.Select(static entry =>
                new LogbookRecord(string.Empty, entry.StartedAtUtc, entry.Callsign, entry.FrequencyMegahertz,
                    entry.Mode ?? string.Empty, entry.RstSent ?? string.Empty, entry.RstReceived ?? string.Empty,
                    string.Empty, string.Empty)).ToArray());
        }
        if (requestVersion != _requestVersion || _disposed) return;
        string? selectedId = SelectedRecord?.Id;
        Records.Clear();
        foreach (LogbookRecord entry in page.Entries) Records.Add(entry);
        SelectedRecord = Records.FirstOrDefault(record => record.Id == selectedId);
        _page = page.Page;
        _pages = Math.Max(1, (page.MatchingCount + page.PageSize - 1) / page.PageSize);
        _canEdit = page.CanEdit && !_readOnly;
        _stationId = page.StationId;
        Summary = UiText.Format("LogManageSummary", page.TotalCount, page.MatchingCount);
        NotifyState();
        if (_management is not null)
        {
            IReadOnlyList<LogbookBackup> backups = await _management.GetLogbookBackupsAsync(_stationId, _lifetime.Token).ConfigureAwait(true);
            Backups.Clear();
            foreach (LogbookBackup backup in backups) Backups.Add(backup);
        }
    }

    public void BeginEdit()
    {
        if (!CanModifySelected || SelectedRecord is not { } record) return;
        EditCallsign = record.Callsign;
        EditDateUtc = record.StartedAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        EditFrequency = record.FrequencyMegahertz?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;
        EditMode = record.Mode;
        EditRstSent = record.RstSent;
        EditRstReceived = record.RstReceived;
        EditComment = record.Comment;
        foreach (string property in new[] { nameof(EditCallsign), nameof(EditDateUtc), nameof(EditFrequency), nameof(EditMode),
                     nameof(EditRstSent), nameof(EditRstReceived), nameof(EditComment) }) Notify(property);
        Notice = string.Empty;
        IsEditing = true;
    }

    public void CancelEdit() => IsEditing = false;

    public async Task SaveEditAsync()
    {
        if (_management is null || !IsEditing || SelectedRecord is null || !CanEdit) return;
        if (!DateTimeOffset.TryParseExact(EditDateUtc, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset timestamp))
        { Notice = UiText.Get("LogManageInvalidDate"); return; }
        decimal? frequency = null;
        if (!string.IsNullOrWhiteSpace(EditFrequency))
        {
            if (!decimal.TryParse(EditFrequency.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out decimal parsed) || parsed <= 0)
            { Notice = UiText.Get("LogManageInvalidFrequency"); return; }
            frequency = parsed;
        }
        await RunAsync(async () =>
        {
            await _management.UpdateLogbookRecordAsync(SelectedRecord.Id,
                new(timestamp, EditCallsign, frequency, EditMode, EditRstSent, EditRstReceived, EditComment), _stationId, _lifetime.Token).ConfigureAwait(true);
            IsEditing = false;
            await RefreshCoreAsync().ConfigureAwait(true);
            Notice = UiText.Get("LogManageSaved");
        }).ConfigureAwait(true);
    }

    public async Task DeleteSelectedAsync()
    {
        if (_management is null || !CanModifySelected || SelectedRecord is null) return;
        await RunAsync(async () =>
        {
            await _management.DeleteLogbookRecordAsync(SelectedRecord.Id, _stationId, _lifetime.Token).ConfigureAwait(true);
            await RefreshCoreAsync().ConfigureAwait(true);
            Notice = UiText.Get("LogManageDeleted");
        }).ConfigureAwait(true);
    }

    public async Task ImportAsync(string path)
    {
        if (_management is null || !CanImport) return;
        await RunAsync(async () =>
        {
            if (new FileInfo(path).Length > 20 * 1024 * 1024) { Notice = UiText.Get("LogManageTooLarge"); return; }
            string content = await File.ReadAllTextAsync(path, _lifetime.Token).ConfigureAwait(true);
            LogbookChangeResponse result = await _management.ImportLogbookAsync(content, _stationId, _lifetime.Token).ConfigureAwait(true);
            _page = 1;
            SearchText = string.Empty;
            await RefreshCoreAsync().ConfigureAwait(true);
            Notice = UiText.Format("LogManageImported", result.Changed, result.Skipped);
        }).ConfigureAwait(true);
    }

    public async Task ExportAsync(string path)
    {
        if (_management is null || !CanTransfer) return;
        await RunAsync(async () =>
        {
            LogbookExport result = await _management.ExportLogbookAsync(SearchText, _stationId, _lifetime.Token).ConfigureAwait(true);
            string temporary = path + "." + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture) + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, result.Content, _lifetime.Token).ConfigureAwait(true);
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
            Notice = UiText.Format("LogManageExported", result.Count);
        }).ConfigureAwait(true);
    }

    public async Task BackupAsync()
    {
        if (_management is null || !CanImport) return;
        await RunAsync(async () =>
        {
            await _management.CreateLogbookBackupAsync(_stationId, _lifetime.Token).ConfigureAwait(true);
            await RefreshCoreAsync().ConfigureAwait(true);
            Notice = UiText.Get("LogManageBackupSaved");
        }).ConfigureAwait(true);
    }

    public async Task RestoreAsync(LogbookBackup backup)
    {
        if (_management is null || !CanImport) return;
        await RunAsync(async () =>
        {
            await _management.RestoreLogbookBackupAsync(backup.Id, _stationId, _lifetime.Token).ConfigureAwait(true);
            _page = 1;
            SearchText = string.Empty;
            await RefreshCoreAsync().ConfigureAwait(true);
            Notice = UiText.Get("LogManageRestored");
        }).ConfigureAwait(true);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_disposed || IsBusy) return;
        IsBusy = true;
        Notice = string.Empty;
        try { await action().ConfigureAwait(true); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (HttpRequestException exception)
        {

            Notice = UiText.Get(exception.StatusCode switch
            {
                HttpStatusCode.Conflict => "LogManageConflict",
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "LogManageReadOnly",
                HttpStatusCode.BadRequest => "LogManageInvalidData",
                HttpStatusCode.NotFound => "LogManageOldServer",
                _ => "LogManageConnectionError"
            });
        }
        catch (OperationCanceledException) { Notice = UiText.Get("LogManageConnectionError"); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
        { Notice = UiText.Get("LogManageFileError"); }
        finally { IsBusy = false; }
    }

    private async Task WatchAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (AgentEvent item in _agent.WatchEventsAsync(cancellationToken).ConfigureAwait(false))
            {
                if (item.Type != AgentEventType.QsoLogged && item.Code != "logbook.changed") continue;
                _context.Post(async state =>
                {
                    LogbookManagementViewModel target = (LogbookManagementViewModel)state!;
                    if (target._disposed) return;
                    if (target.IsEditing) target.Notice = UiText.Get("LogManageChangedWhileEditing");
                    else if (!target.IsBusy) await target.LoadAsync().ConfigureAwait(true);
                }, this);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException or NotSupportedException)
        {
            _context.Post(state => { if (!_disposed) Notice = UiText.Get("LogManageLiveDisconnected"); }, null);
        }
    }

    private void NotifyState()
    {
        foreach (string property in new[] { nameof(CanBrowse), nameof(CanEdit), nameof(CanModifySelected), nameof(CanImport),
                     nameof(CanTransfer), nameof(CanPrevious), nameof(CanNext), nameof(PageSummary) }) Notify(property);
    }
    private void Notify([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        GC.SuppressFinalize(this);
    }
}
