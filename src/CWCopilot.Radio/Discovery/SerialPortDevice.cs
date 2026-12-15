namespace CWCopilot.Radio.Discovery;

public sealed record SerialPortDevice
{
    public SerialPortDevice(string portName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        PortName = portName.Trim();
    }

    public string PortName { get; }
}

