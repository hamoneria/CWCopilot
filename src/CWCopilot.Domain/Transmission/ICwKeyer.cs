using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Domain.Transmission;

public interface ICwKeyer : IAsyncDisposable
{
    string DisplayName { get; }

    bool IsHardware { get; }

    Task SendAsync(MorseKeyingPlan plan, CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}
