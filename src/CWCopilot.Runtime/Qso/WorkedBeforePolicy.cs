using CWCopilot.Contracts;
using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Runtime.Qso;

public sealed record WorkedBeforeMatch(
    string Callsign,
    string BandName,
    bool IsWorkedBefore,
    bool InCurrentSession,
    DateTimeOffset? LastWorkedAtUtc);

public sealed class WorkedBeforePolicy
{
    public const int DefaultPersistedWindowHours = 24;
    public const int MaximumPersistedWindowHours = 8_760;

    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _persistedWindow;
    private readonly Dictionary<string, DateTimeOffset> _persisted = new(StringComparer.Ordinal);
    private readonly HashSet<string> _currentSession = new(StringComparer.Ordinal);

    public WorkedBeforePolicy(
        IEnumerable<AgentLogbookEntry> persistedEntries,
        TimeProvider timeProvider,
        TimeSpan persistedWindow)
    {
        ArgumentNullException.ThrowIfNull(persistedEntries);
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        if (persistedWindow < TimeSpan.Zero ||
            persistedWindow > TimeSpan.FromHours(MaximumPersistedWindowHours))
        {
            throw new ArgumentOutOfRangeException(nameof(persistedWindow));
        }

        _persistedWindow = persistedWindow;
        DateTimeOffset cutoff = _timeProvider.GetUtcNow() - persistedWindow;
        foreach (AgentLogbookEntry entry in persistedEntries)
        {
            if (persistedWindow == TimeSpan.Zero ||
                entry.StartedAtUtc.ToUniversalTime() < cutoff ||
                entry.FrequencyMegahertz is not decimal frequencyMegahertz)
            {
                continue;
            }

            long frequencyHz;
            try
            {
                frequencyHz = checked((long)Math.Round(
                    frequencyMegahertz * 1_000_000m,
                    MidpointRounding.AwayFromZero));
            }
            catch (OverflowException)
            {
                continue;
            }

            string key = BuildKey(entry.Callsign, frequencyHz, out _, out _);
            DateTimeOffset workedAtUtc = entry.StartedAtUtc.ToUniversalTime();
            if (!_persisted.TryGetValue(key, out DateTimeOffset existing) ||
                workedAtUtc > existing)
            {
                _persisted[key] = workedAtUtc;
            }
        }
    }

    public WorkedBeforeMatch Evaluate(string callsign, long frequencyHz)
    {
        string key = BuildKey(callsign, frequencyHz, out string normalized, out string band);
        bool current = _currentSession.Contains(key);
        bool persisted = _persisted.TryGetValue(key, out DateTimeOffset lastWorkedAtUtc) &&
            _persistedWindow > TimeSpan.Zero &&
            lastWorkedAtUtc >= _timeProvider.GetUtcNow() - _persistedWindow;
        return new WorkedBeforeMatch(
            normalized,
            band,
            current || persisted,
            current,
            persisted ? lastWorkedAtUtc : null);
    }

    public void MarkWorked(string callsign, long frequencyHz)
    {
        string key = BuildKey(callsign, frequencyHz, out _, out _);
        _currentSession.Add(key);
    }

    public static string NormalizeCallsign(string callsign)
        => CallsignIdentity.NormalizeBase(callsign);

    private static string BuildKey(
        string callsign,
        long frequencyHz,
        out string normalizedCallsign,
        out string bandName)
    {
        normalizedCallsign = NormalizeCallsign(callsign);
        RadioFrequency frequency = new(frequencyHz);
        bandName = IaruRegion1CwBandCatalog.Find(frequency)?.Name ??
            $"frequency:{frequencyHz}";
        return $"{normalizedCallsign}|{bandName.ToUpperInvariant()}";
    }
}
