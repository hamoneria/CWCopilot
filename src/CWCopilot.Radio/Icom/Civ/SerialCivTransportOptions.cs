namespace CWCopilot.Radio.Icom.Civ;

public sealed record SerialCivTransportOptions
{
    public SerialCivTransportOptions(string portName, int baudRate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(portName);
        if (baudRate is < 300 or > 921_600)
        {
            throw new ArgumentOutOfRangeException(nameof(baudRate), baudRate, "Unsupported baud rate.");
        }

        PortName = portName.Trim();
        BaudRate = baudRate;
    }

    public string PortName { get; }

    public int BaudRate { get; }
}

