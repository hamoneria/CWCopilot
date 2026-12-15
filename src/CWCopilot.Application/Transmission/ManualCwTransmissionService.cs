using CWCopilot.Domain.Telegraphy;
using CWCopilot.Domain.Transmission;

namespace CWCopilot.Application.Transmission;

public sealed class ManualCwTransmissionService(ICwKeyer keyer)
{
    private readonly ICwKeyer _keyer = keyer ?? throw new ArgumentNullException(nameof(keyer));

    public async Task<MorseKeyingPlan> SendAsync(
        string text,
        int wordsPerMinute,
        bool operatorConfirmed,
        CancellationToken cancellationToken = default)
    {
        if (!operatorConfirmed)
        {
            throw new InvalidOperationException("Operator confirmation is required before sending CW.");
        }

        if (_keyer.IsHardware)
        {
            throw new InvalidOperationException(
                "Hardware CW transmission is not enabled by the current safety policy.");
        }

        MorseKeyingPlan plan = MorseKeyingEncoder.Encode(text, wordsPerMinute);
        await _keyer.SendAsync(plan, cancellationToken).ConfigureAwait(false);
        return plan;
    }

    public Task StopAsync(CancellationToken cancellationToken = default) =>
        _keyer.StopAsync(cancellationToken);
}
