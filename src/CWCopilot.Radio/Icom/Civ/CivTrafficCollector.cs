namespace CWCopilot.Radio.Icom.Civ;

public sealed class CivTrafficCollector(TimeProvider timeProvider) : ICivTrafficSink
{
    private readonly object _syncRoot = new();
    private readonly List<CivTrafficRecord> _records = [];

    public IReadOnlyList<CivTrafficRecord> GetSnapshot()
    {
        lock (_syncRoot)
        {
            return _records.ToArray();
        }
    }

    public void Record(CivTrafficDirection direction, ReadOnlySpan<byte> bytes)
    {
        lock (_syncRoot)
        {
            _records.Add(new CivTrafficRecord(timeProvider.GetUtcNow(), direction, bytes));
        }
    }
}

