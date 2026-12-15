using CWCopilot.Radio.Icom.Civ;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Agent;

public interface IIcom7100SessionTransportFactory
{
    ICivTransport Create(Icom7100Settings settings);
}
