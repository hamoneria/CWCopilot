using CWCopilot.Radio.Icom.Civ;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

public sealed class Icom7100SessionTransportFactory : IIcom7100SessionTransportFactory
{
    public ICivTransport Create(Icom7100Settings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (string.IsNullOrWhiteSpace(settings.PortName))
        {
            throw new InvalidOperationException("IC-7100 COM port is not configured.");
        }

        return new SerialCivTransport(
            new SerialCivTransportOptions(settings.PortName, settings.BaudRate),
            NullCivTrafficSink.Instance);
    }
}
