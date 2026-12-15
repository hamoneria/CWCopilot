namespace CWCopilot.Radio.Discovery;

public interface ISerialPortDiscovery
{
    IReadOnlyList<SerialPortDevice> Discover();
}

