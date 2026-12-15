namespace CWCopilot.Agent;

public interface IAgentAudioSamplerFactory
{
    IAgentAudioSampler Create(string deviceId);
}
