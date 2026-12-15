namespace CWCopilot.Radio.Icom.Civ;

public sealed class CivTrafficRecord
{
    private readonly byte[] _bytes;

    public CivTrafficRecord(
        DateTimeOffset timestamp,
        CivTrafficDirection direction,
        ReadOnlySpan<byte> bytes)
    {
        Timestamp = timestamp;
        Direction = direction;
        _bytes = bytes.ToArray();
    }

    public DateTimeOffset Timestamp { get; }

    public CivTrafficDirection Direction { get; }

    public ReadOnlyMemory<byte> Bytes => _bytes;
}

