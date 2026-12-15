using CWCopilot.Domain.Qso;
using CWCopilot.Storage.Adif;

namespace CWCopilot.Agent;

public sealed class AgentStationLogbookStore(
    AgentStationProfileStore stationStore,
    string logbookDirectory,
    TimeProvider timeProvider)
{
    private readonly string _logbookDirectory = Path.GetFullPath(
        string.IsNullOrWhiteSpace(logbookDirectory)
            ? throw new ArgumentException("Logbook directory is required.", nameof(logbookDirectory))
            : logbookDirectory);

    public async Task<IReadOnlyList<AdifLogRecord>> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        string path = await ResolveActivePathAsync(cancellationToken).ConfigureAwait(false);
        return await new AdifLogReader(path).ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task AppendAsync(
        QsoLogEntry entry,
        string stationCallsign,
        CancellationToken cancellationToken = default)
    {
        string path = await ResolveActivePathAsync(cancellationToken).ConfigureAwait(false);
        using AdifLogStore store = new(path, timeProvider);
        await store.AppendAsync(entry, stationCallsign, cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<AdifLogbookManager> OpenManagementAsync(CancellationToken cancellationToken = default) =>
        OpenManagementAsync(null, cancellationToken);

    public async Task<AdifLogbookManager> OpenManagementAsync(string? expectedStationId, CancellationToken cancellationToken = default)
    {
        ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken).ConfigureAwait(false);
        if (expectedStationId is not null && expectedStationId != station.Id) throw new AdifLogbookConflictException();
        string fileName = station.Id.Equals("default", StringComparison.OrdinalIgnoreCase)
            ? "cwcopilot.adi" : $"cwcopilot-{station.Id}.adi";
        return new(Path.Combine(_logbookDirectory, fileName), timeProvider, station.Id);
    }

    private async Task<string> ResolveActivePathAsync(CancellationToken cancellationToken)
    {
        ActiveAgentStationProfile station = await stationStore.GetActiveAsync(cancellationToken)
            .ConfigureAwait(false);
        string fileName = station.Id.Equals("default", StringComparison.OrdinalIgnoreCase)
            ? "cwcopilot.adi"
            : $"cwcopilot-{station.Id}.adi";
        return Path.Combine(_logbookDirectory, fileName);
    }
}
