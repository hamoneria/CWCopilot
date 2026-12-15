using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Web;

public static class WebRobotPolicy
{
    public static WebRobotPreview Create(WebRobotRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RadioFrequency frequency = new(request.FrequencyHz);
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        if (band is null || frequency < band.CwStart || frequency > band.CwEnd)
        {
            throw new InvalidOperationException("The QSO robot is allowed only within the CW segment.");
        }
        if (request.WordsPerMinute is < AgentProtocol.MinimumCwWordsPerMinute or
                > AgentProtocol.MaximumCwWordsPerMinute ||
            request.RfPowerLevel is < 0 or > AgentProtocol.MaximumRfPowerLevel ||
            request.SessionDurationSeconds is < 30 or
                > AgentProtocol.MaximumQsoRobotSessionDurationSeconds ||
            request.MaximumCqCalls is < 1 or > 3 ||
            request.QuietSeconds is < 0 or > 3_600 ||
            request.ReplyWaitSeconds is < 5 or > 120 ||
            request.CycleListenSeconds is < 5 or > 7_200)
        {
            throw new InvalidOperationException(
                "Check robot parameters: WPM 6–48, RF 0–255, session 30–28800, " +
                "CQ 1–3, quiet interval 0–3600, reply 5–120, and RX cycle 5–7200 seconds.");
        }

        string strategy = request.InitiateCq
            ? "Wait for incoming CQ and transmit CQ periodically"
            : "Only wait for and answer incoming CQ";
        string plan = request.InitiateCq
            ? $"RX {request.QuietSeconds} s → up to {request.MaximumCqCalls} CQ calls → " +
              $"reply windows of {request.ReplyWaitSeconds} s → RX {request.CycleListenSeconds} s → repeat"
            : "Continuous RX → answer incoming CQ → standard QSO → return to RX";
        return new WebRobotPreview(
            request.FrequencyHz,
            request.WordsPerMinute,
            request.RfPowerLevel,
            request.SessionDurationSeconds,
            request.InitiateCq,
            request.MaximumCqCalls,
            strategy,
            plan);
    }
}
