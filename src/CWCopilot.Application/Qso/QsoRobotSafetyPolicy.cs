using CWCopilot.Domain.Radio;

namespace CWCopilot.Application.Qso;

public sealed class QsoRobotSafetyPolicy
{
    private readonly QsoRobotSafetyOptions _options;

    public QsoRobotSafetyPolicy(QsoRobotSafetyOptions? options = null)
    {
        _options = options ?? new QsoRobotSafetyOptions();
        ValidateOptions(_options);
    }

    public QsoRobotPolicyDecision Evaluate(QsoRobotTransmitContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.StopRequested)
        {
            return Deny(
                "stop_requested",
                "STOP was requested; automatic transmission is forbidden.",
                context);
        }

        if (!_options.OperatorEnabled)
        {
            return Deny(
                "operator_lock",
                "The operator did not explicitly enable QSO robot.",
                context);
        }

        if (!_options.AgentAutomaticTransmitCapabilityEnabled)
        {
            return Deny(
                "agent_capability_lock",
                "The Agent does not allow automatic TX.",
                context);
        }

        if (!context.OperatorProfileConfigured)
        {
            return Deny(
                "operator_profile_missing",
                "The operator profile is not configured.",
                context);
        }

        if (!context.RadioReady)
        {
            return Deny(
                "radio_not_ready",
                "The radio did not confirm readiness for transmission.",
                context);
        }

        if (!context.ReceivePipelineHealthy)
        {
            return Deny(
                "receive_pipeline_unhealthy",
                "The receive path is not ready; automatic reply is forbidden.",
                context);
        }

        if (!IsRecommendedCwFrequency(context.FrequencyHz))
        {
            return Deny(
                "frequency_outside_cw_segment",
                "The frequency is outside the recommended CW segment.",
                context);
        }

        if (context.RfPowerLevel is < 0 || context.RfPowerLevel > _options.MaximumRfPowerLevel)
        {
            return Deny(
                "rf_power_limit",
                "RF power exceeds the QSO robot policy.",
                context);
        }

        if (context.MessageCharacters is < 1 ||
            context.MessageCharacters > _options.MaximumMessageCharacters)
        {
            return Deny(
                "message_length_limit",
                "Message length exceeds the QSO robot policy.",
                context);
        }

        if (context.EstimatedDuration <= TimeSpan.Zero ||
            context.EstimatedDuration > _options.MaximumMessageDuration)
        {
            return Deny(
                "message_duration_limit",
                "Message duration exceeds the QSO robot policy.",
                context);
        }

        if (context.AttemptsAlreadyMade < 0 ||
            context.AttemptsAlreadyMade >= _options.MaximumAttemptsPerQso)
        {
            return Deny(
                "attempt_limit",
                "The automatic QSO attempt limit is exhausted.",
                context);
        }

        if (context.SessionElapsed < TimeSpan.Zero ||
            context.SessionElapsed >= _options.MaximumSessionDuration)
        {
            return Deny(
                "session_timeout",
                "The automatic session time limit has expired.",
                context);
        }

        if (!IsWithinAllowedUtcWindow(context.EvaluatedAtUtc))
        {
            return Deny(
                "outside_time_window",
                "The current UTC time is outside the allowed TX window.",
                context);
        }

        return new QsoRobotPolicyDecision(
            true,
            "allowed",
            "All policy constraints passed; this decision does not command hardware.",
            context.EvaluatedAtUtc);
    }

    private bool IsWithinAllowedUtcWindow(DateTimeOffset timestamp)
    {
        if (_options.AllowedFromUtc is not TimeOnly from ||
            _options.AllowedUntilUtc is not TimeOnly until)
        {
            return true;
        }

        TimeOnly current = TimeOnly.FromDateTime(timestamp.UtcDateTime);
        return from <= until
            ? current >= from && current <= until
            : current >= from || current <= until;
    }

    private static bool IsRecommendedCwFrequency(long frequencyHz)
    {
        if (frequencyHz is < RadioFrequency.MinimumHertz or > RadioFrequency.MaximumHertz)
        {
            return false;
        }

        RadioFrequency frequency = new(frequencyHz);
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        return band is not null && frequency >= band.CwStart && frequency <= band.CwEnd;
    }

    private static QsoRobotPolicyDecision Deny(
        string code,
        string reason,
        QsoRobotTransmitContext context) =>
        new(false, code, reason, context.EvaluatedAtUtc);

    private static void ValidateOptions(QsoRobotSafetyOptions options)
    {
        if (options.MaximumRfPowerLevel is < 0 or > 255)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "The RF power limit is invalid.");
        }

        if (options.MaximumMessageCharacters <= 0 ||
            options.MaximumMessageDuration <= TimeSpan.Zero ||
            options.MaximumAttemptsPerQso <= 0 ||
            options.MaximumSessionDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "QSO robot limits must be positive.");
        }

        if (options.AllowedFromUtc.HasValue != options.AllowedUntilUtc.HasValue)
        {
            throw new ArgumentException(
                "The UTC window must contain both boundaries or remain unset.",
                nameof(options));
        }
    }
}
