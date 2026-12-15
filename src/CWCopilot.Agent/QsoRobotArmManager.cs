using System.Security.Cryptography;
using System.Text;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;

namespace CWCopilot.Agent;

public sealed class QsoRobotArmManager(
    AgentOptions options,
    TimeProvider timeProvider)
{
    private readonly object _syncRoot = new();
    private ArmState? _current;

    public QsoRobotArmStatus GetStatus()
    {
        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            return ToStatus(_current);
        }
    }

    public QsoRobotArmStatus Arm(
        QsoRobotArmRequest request,
        string leaseToken,
        OperatorLeaseSummary lease,
        IEnumerable<string>? allowedTransmitBands,
        IReadOnlyDictionary<string, int>? maximumRfPowerLevelsByBand = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(lease);
        if (!options.AutomaticTxCapabilityEnabled)
        {
            throw new InvalidOperationException(
                "Automatic TX capability is disabled in the Agent configuration.");
        }

        if (!string.Equals(
                request.Confirmation,
                AgentProtocol.QsoRobotArmConfirmation,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Enabling QSO robot TX requires separate explicit confirmation.");
        }

        ValidateRequest(request);
        TransmitBandPolicy.EnsureAllowed(
            allowedTransmitBands,
            new RadioFrequency(request.FrequencyHz));
        TransmitPowerLimitPolicy.EnsureWithinLimit(
            allowedTransmitBands,
            maximumRfPowerLevelsByBand,
            new RadioFrequency(request.FrequencyHz),
            request.RfPowerLevel);
        lock (_syncRoot)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpired(now);
            DateTimeOffset expiresAt = now.AddSeconds(request.DurationSeconds);
            if (expiresAt > lease.ExpiresAtUtc)
            {
                throw new InvalidOperationException(
                    "QSO robot permission cannot outlive the operator lease.");
            }

            _current = new ArmState(
                leaseToken,
                expiresAt,
                request.FrequencyHz,
                request.RfPowerLevel,
                request.WordsPerMinute,
                request.MaximumMessages);
            return ToStatus(_current);
        }
    }

    public QsoRobotArmStatus AuthorizeAndConsume(
        string leaseToken,
        SendCwRequest request)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaseToken);
        ArgumentNullException.ThrowIfNull(request);
        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            if (_current is null || !TokenEquals(_current.LeaseToken, leaseToken))
            {
                throw new UnauthorizedAccessException(
                    "QSO robot TX is not armed, has expired, or belongs to another lease.");
            }

            if (!string.Equals(
                    request.Confirmation,
                    AgentProtocol.QsoRobotCwConfirmation,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The command does not contain separate QSO robot TX confirmation.");
            }

            if (request.FrequencyHz != _current.FrequencyHz ||
                request.RfPowerLevel > _current.RfPowerLevel ||
                request.WordsPerMinute != _current.WordsPerMinute)
            {
                throw new InvalidOperationException(
                    "Message parameters are outside the bounded QSO robot permission.");
            }

            if (_current.RemainingMessages <= 0)
            {
                throw new InvalidOperationException(
                    "The QSO robot message limit is exhausted.");
            }

            _current = _current with { RemainingMessages = _current.RemainingMessages - 1 };
            if (_current.RemainingMessages == 0)
            {
                _current = null;
            }

            return ToStatus(_current);
        }
    }

    public bool Disarm()
    {
        lock (_syncRoot)
        {
            bool wasArmed = _current is not null;
            _current = null;
            return wasArmed;
        }
    }

    public bool Disarm(string leaseToken)
    {
        if (string.IsNullOrWhiteSpace(leaseToken))
        {
            return false;
        }

        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            if (_current is null || !TokenEquals(_current.LeaseToken, leaseToken))
            {
                return false;
            }

            _current = null;
            return true;
        }
    }

    private static void ValidateRequest(QsoRobotArmRequest request)
    {
        RadioFrequency frequency = new(request.FrequencyHz);
        CwBandRecommendation? band = IaruRegion1CwBandCatalog.Find(frequency);
        if (band is null || frequency < band.CwStart || frequency > band.CwEnd)
        {
            throw new ArgumentException(
                "QSO robot can only be armed inside a reference CW segment.",
                nameof(request));
        }

        if (request.RfPowerLevel is < 0 or > AgentProtocol.MaximumRfPowerLevel)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "RF power must be between 0 and 255.");
        }

        if (request.WordsPerMinute is < AgentProtocol.MinimumCwWordsPerMinute or
            > AgentProtocol.MaximumCwWordsPerMinute)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "QSO robot speed must be between 6 and 48 WPM.");
        }

        if (request.DurationSeconds is < 10 or > AgentProtocol.MaximumQsoRobotArmDurationSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "The QSO robot arm duration is invalid.");
        }

        if (request.MaximumMessages is < 1 or > AgentProtocol.MaximumQsoRobotMessagesPerArm)
        {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "The QSO robot message limit is invalid.");
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        if (_current?.ExpiresAtUtc <= now)
        {
            _current = null;
        }
    }

    private QsoRobotArmStatus ToStatus(ArmState? state) => new(
        options.AutomaticTxCapabilityEnabled,
        state is not null,
        state?.ExpiresAtUtc,
        state?.FrequencyHz,
        state?.RfPowerLevel,
        state?.WordsPerMinute,
        state?.RemainingMessages ?? 0);

    private static bool TokenEquals(string expected, string actual)
    {
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        byte[] actualBytes = Encoding.UTF8.GetBytes(actual);
        return expectedBytes.Length == actualBytes.Length &&
            CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    private sealed record ArmState(
        string LeaseToken,
        DateTimeOffset ExpiresAtUtc,
        long FrequencyHz,
        int RfPowerLevel,
        int WordsPerMinute,
        int RemainingMessages);
}
