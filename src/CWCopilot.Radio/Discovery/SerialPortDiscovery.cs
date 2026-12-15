using System.IO.Ports;

namespace CWCopilot.Radio.Discovery;

public sealed class SerialPortDiscovery : ISerialPortDiscovery
{
    public IReadOnlyList<SerialPortDevice> Discover() =>
        SerialPort.GetPortNames()
            .OrderBy(GetComPortNumber)
            .ThenBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .Select(static name => new SerialPortDevice(name))
            .ToArray();

    private static int GetComPortNumber(string portName)
    {
        const string prefix = "COM";
        return portName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
               int.TryParse(portName.AsSpan(prefix.Length), out int portNumber)
            ? portNumber
            : int.MaxValue;
    }
}

