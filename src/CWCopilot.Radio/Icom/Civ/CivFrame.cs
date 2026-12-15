namespace CWCopilot.Radio.Icom.Civ;

public sealed class CivFrame
{
    private readonly byte[] _data;

    public CivFrame(
        byte destinationAddress,
        byte sourceAddress,
        byte command,
        ReadOnlySpan<byte> data = default)
    {
        DestinationAddress = destinationAddress;
        SourceAddress = sourceAddress;
        Command = command;
        _data = data.ToArray();
    }

    public byte DestinationAddress { get; }

    public byte SourceAddress { get; }

    public byte Command { get; }

    public ReadOnlyMemory<byte> Data => _data;
}

