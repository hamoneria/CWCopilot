using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Web;

public static class WebTransmitPolicy
{
    public static WebTransmitPreview Create(WebTransmitRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string text = request.Text?.Trim().ToUpperInvariant() ?? string.Empty;
        if (text.Length is < 1 or > AgentProtocol.MaximumConfirmedCwCharacters)
        {
            throw new InvalidOperationException(
                $"CW text must contain from 1 to " +
                $"{AgentProtocol.MaximumConfirmedCwCharacters} characters.");
        }
        if (request.WordsPerMinute is < 6 or > 48)
        {
            throw new InvalidOperationException("Speed must be between 6 and 48 WPM.");
        }
        if (request.RfPowerLevel is < 0 or > TransmitPowerLimitPolicy.FullScaleRfPowerLevel)
        {
            throw new InvalidOperationException("RF power must be between 0 and 255.");
        }

        RadioFrequency frequency = new(request.FrequencyHz);
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        if (band is null || frequency < band.CwStart || frequency > band.CwEnd)
        {
            throw new InvalidOperationException(
                "Transmission is allowed only within the reference CW segment.");
        }

        MorseKeyingPlan plan = MorseKeyingEncoder.Encode(text, request.WordsPerMinute);
        if (plan.TotalDuration >
            TimeSpan.FromSeconds(AgentProtocol.MaximumConfirmedCwDurationSeconds))
        {
            throw new InvalidOperationException(
                $"Estimated duration exceeds " +
                $"{AgentProtocol.MaximumConfirmedCwDurationSeconds} seconds.");
        }

        return new WebTransmitPreview(
            plan.Text,
            MorseAlphabet.EncodeText(plan.Text),
            plan.WordsPerMinute,
            request.FrequencyHz,
            request.RfPowerLevel,
            plan.TotalDuration.TotalSeconds,
            band.Name);
    }
}
