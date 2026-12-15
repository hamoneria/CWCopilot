namespace CWCopilot.Radio.Icom.Civ;

public interface ICivTrafficSink
{
    void Record(CivTrafficDirection direction, ReadOnlySpan<byte> bytes);
}

