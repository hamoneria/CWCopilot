namespace CWCopilot.Radio.Icom.Civ;

public sealed class NullCivTrafficSink : ICivTrafficSink
{
    public static NullCivTrafficSink Instance { get; } = new();

    private NullCivTrafficSink()
    {
    }

    public void Record(CivTrafficDirection direction, ReadOnlySpan<byte> bytes)
    {
    }
}
