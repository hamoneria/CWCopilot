using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop.ViewModels;

public sealed class LogbookWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly IAgentApiClient _agent;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SynchronizationContext _uiContext;
    private readonly HashSet<string> _knownEntries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentLogbookEntry> _entriesByKey =
        new(StringComparer.Ordinal);
    private string _summary = UiText.Get("LogbookLoading");
    private int _totalCount;
    private long _lastLoggedEventSequence;
    private Task? _watchTask;
    private bool _disposed;

    public LogbookWindowViewModel(IAgentApiClient agent)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<string> Entries { get; } = [];

    public string Summary
    {
        get => _summary;
        private set
        {
            if (_summary == value)
            {
                return;
            }

            _summary = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
        }
    }

    public async Task LoadAsync()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _watchTask ??= WatchLogbookAsync(_lifetime.Token);
        HashSet<string> keysBeforeRequest = new(
            _knownEntries,
            StringComparer.Ordinal);
        try
        {
            AgentLogbookResponse logbook = await _agent.GetLogbookAsync(
                    limit: 500,
                    _lifetime.Token)
                .ConfigureAwait(true);
            HashSet<string> snapshotKeys = new(StringComparer.Ordinal);
            foreach (AgentLogbookEntry entry in logbook.Entries)
            {
                string key = BuildKey(entry);
                snapshotKeys.Add(key);
                _knownEntries.Add(key);
                _entriesByKey[key] = entry;
            }

            int liveEntriesMissingFromSnapshot = _knownEntries.Count(key =>
                !keysBeforeRequest.Contains(key) &&
                !snapshotKeys.Contains(key));
            _totalCount = Math.Max(
                _totalCount,
                logbook.TotalCount + liveEntriesMissingFromSnapshot);
            RebuildEntries();
            Summary = _totalCount == 0
                ? UiText.Get("LogbookEmpty")
                : UiText.Format(
                    "LogbookCountSummary",
                    _totalCount,
                    Entries.Count);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            Summary = UiText.Get("LoadingCancelled");
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException)
        {
            Summary = UiText.DescribeFailure(exception);
        }
    }

    private async Task WatchLogbookAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (AgentEvent agentEvent in _agent
                               .WatchEventsAsync(cancellationToken)
                               .ConfigureAwait(false))
            {
                if (agentEvent.Type != AgentEventType.QsoLogged ||
                    agentEvent.LoggedQso is not AgentLogbookEntry entry)
                {
                    continue;
                }
                if (agentEvent.Sequence <= _lastLoggedEventSequence)
                {
                    continue;
                }
                _lastLoggedEventSequence = agentEvent.Sequence;

                _uiContext.Post(
                    static state =>
                    {
                        (LogbookWindowViewModel target, AgentLogbookEntry value) =
                            ((LogbookWindowViewModel, AgentLogbookEntry))state!;
                        target.ApplyLoggedQso(value);
                    },
                    (this, entry));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal close.
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidDataException)
        {
            _uiContext.Post(
                static state =>
                {
                    (LogbookWindowViewModel target, string message) =
                        ((LogbookWindowViewModel, string))state!;
                    if (!target._disposed)
                    {
                        target.Summary = message;
                    }
                },
                (this, UiText.DescribeFailure(exception)));
        }
    }

    private void ApplyLoggedQso(AgentLogbookEntry entry)
    {
        string key = BuildKey(entry);
        if (_disposed || !_knownEntries.Add(key))
        {
            return;
        }

        _entriesByKey[key] = entry;
        Entries.Insert(0, Format(entry));
        _totalCount++;
        Summary = UiText.Format("LogbookCountSummary", _totalCount, Entries.Count);
    }

    private void RebuildEntries()
    {
        Entries.Clear();
        foreach (AgentLogbookEntry entry in _entriesByKey.Values
                     .OrderByDescending(static entry => entry.StartedAtUtc))
        {
            Entries.Add(Format(entry));
        }
    }

    private static string BuildKey(AgentLogbookEntry entry) =>
        $"{entry.StartedAtUtc.ToUniversalTime():O}|" +
        $"{entry.Callsign.Trim().ToUpperInvariant()}|" +
        $"{entry.FrequencyMegahertz?.ToString(CultureInfo.InvariantCulture) ?? "?"}";

    private static string Format(AgentLogbookEntry entry)
    {
        string frequency = entry.FrequencyMegahertz?.ToString(
            "0.######",
            CultureInfo.InvariantCulture) ?? "—";
        return $"{entry.StartedAtUtc.ToLocalTime():yyyy-MM-dd HH:mm}  " +
            $"{entry.Callsign,-12}  {frequency,10} MHz  {entry.Mode ?? "—",-4}  " +
            $"RST {entry.RstSent ?? "—"}/{entry.RstReceived ?? "—"}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _lifetime.Cancel();
        GC.SuppressFinalize(this);
    }
}
