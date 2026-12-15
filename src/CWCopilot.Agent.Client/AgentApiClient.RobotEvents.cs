using System.Globalization;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public interface IAgentRobotEventClient
{
    IAsyncEnumerable<AgentEvent> WatchRobotEventsAsync(DateTimeOffset receiveStartedAtUtc, CancellationToken cancellationToken = default);
}

public static class AgentRobotEventClientExtensions
{
    public static IAsyncEnumerable<AgentEvent> WatchRobotEventsAsync(this IAgentApiClient client,
        DateTimeOffset receiveStartedAtUtc, CancellationToken cancellationToken = default) =>
        client is IAgentRobotEventClient replay
            ? replay.WatchRobotEventsAsync(receiveStartedAtUtc, cancellationToken)
            : client.WatchEventsAsync(cancellationToken);
}

public sealed partial class AgentApiClient : IAgentRobotEventClient
{
    public IAsyncEnumerable<AgentEvent> WatchRobotEventsAsync(DateTimeOffset receiveStartedAtUtc, CancellationToken cancellationToken = default) =>
        WatchEventsCoreAsync("api/v1/events?features=robot-events&replayAfter=" +
            Uri.EscapeDataString(receiveStartedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)), cancellationToken);
}
