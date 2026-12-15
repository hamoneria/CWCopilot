using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public interface IAgentAiSettingsClient
{
    Task<AgentAiSettingsResponse> GetAiSettingsAsync(CancellationToken cancellationToken = default);
    Task<AgentAiSettingsResponse> UpdateAiSettingsAsync(UpdateAgentAiSettingsRequest request,
        CancellationToken cancellationToken = default);
    Task<AgentAiTestResponse> TestAiSettingsAsync(TestAgentAiSettingsRequest request,
        CancellationToken cancellationToken = default);
}
