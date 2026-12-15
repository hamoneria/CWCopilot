using System.Security.Cryptography;
using CWCopilot.Contracts;

namespace CWCopilot.Agent;

public sealed class OperatorLeaseManager(TimeProvider timeProvider)
{
    public const int MinimumDurationSeconds = 10;
    public const int MaximumDurationSeconds = 300;
    public const int HandoffRequestDurationSeconds = 60;

    private readonly object _syncRoot = new();
    private OperatorLease? _current;
    private OperatorHandoff? _handoff;

    public OperatorLeaseResponse Acquire(string clientName, int durationSeconds)
    {
        string normalizedName = ValidateClientName(clientName);
        TimeSpan duration = ValidateDuration(durationSeconds);
        lock (_syncRoot)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpired(now);
            if (_current is not null)
            {
                throw new OperatorLeaseUnavailableException(ToSummary(_current));
            }

            _current = new OperatorLease(CreateToken(), normalizedName, now + duration);
            return ToResponse(_current);
        }
    }

    public OperatorHandoffTicket RequestHandoff(string clientName, int durationSeconds)
    {
        string normalizedName = ValidateClientName(clientName);
        ValidateDuration(durationSeconds);
        lock (_syncRoot)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpired(now);
            if (_current is null)
            {
                throw new InvalidOperationException(
                    "Operator control is free; acquire a normal lease instead.");
            }

            if (string.Equals(_current.ClientName, normalizedName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The current operator already owns control.");
            }

            if (_handoff?.State == OperatorHandoffState.Pending)
            {
                throw new InvalidOperationException("Another operator handoff request is pending.");
            }

            if (_handoff?.State == OperatorHandoffState.Approved)
            {
                throw new InvalidOperationException(
                    "The approved operator handoff is still reserved for its requester.");
            }

            _handoff = new OperatorHandoff(
                CreateToken(),
                CreateToken(),
                normalizedName,
                durationSeconds,
                now,
                now.AddSeconds(HandoffRequestDurationSeconds),
                OperatorHandoffState.Pending);
            return new OperatorHandoffTicket(
                _handoff.ClaimToken,
                ToSummary(_handoff));
        }
    }

    public OperatorHandoffSummary? GetHandoffSummary()
    {
        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            return _handoff is null ? null : ToSummary(_handoff);
        }
    }

    public bool CanResolveHandoff(string ownerToken, string requestId)
    {
        if (string.IsNullOrWhiteSpace(ownerToken) || string.IsNullOrWhiteSpace(requestId))
        {
            return false;
        }

        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            return _current is not null &&
                TokenEquals(_current.Token, ownerToken) &&
                _handoff?.State == OperatorHandoffState.Pending &&
                string.Equals(_handoff.RequestId, requestId, StringComparison.Ordinal);
        }
    }

    public OperatorHandoffSummary ApproveHandoff(string ownerToken, string requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        lock (_syncRoot)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpired(now);
            EnsureCanResolve(ownerToken, requestId);
            OperatorHandoff handoff = _handoff!;
            TimeSpan duration = ValidateDuration(handoff.RequestedDurationSeconds);
            _current = new OperatorLease(
                CreateToken(),
                handoff.RequesterClientName,
                now + duration);
            _handoff = handoff with
            {
                State = OperatorHandoffState.Approved,
                ApprovedLease = _current,
                RetainUntilUtc = now.AddSeconds(30)
            };
            return ToSummary(_handoff);
        }
    }

    public OperatorHandoffSummary DenyHandoff(string ownerToken, string requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerToken);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        lock (_syncRoot)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpired(now);
            EnsureCanResolve(ownerToken, requestId);
            _handoff = _handoff! with
            {
                State = OperatorHandoffState.Denied,
                RetainUntilUtc = now.AddSeconds(30)
            };
            return ToSummary(_handoff);
        }
    }

    public OperatorHandoffClaimResponse ClaimHandoff(string claimToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(claimToken);
        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            if (_handoff is null || !TokenEquals(_handoff.ClaimToken, claimToken))
            {
                throw new UnauthorizedAccessException(
                    "Operator handoff claim is missing, expired, or invalid.");
            }

            return new OperatorHandoffClaimResponse(
                _handoff.State,
                _handoff.State == OperatorHandoffState.Approved &&
                    _handoff.ApprovedLease is not null
                    ? ToResponse(_handoff.ApprovedLease)
                    : null);
        }
    }

    public OperatorLeaseResponse Renew(string token, int durationSeconds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        TimeSpan duration = ValidateDuration(durationSeconds);
        lock (_syncRoot)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpired(now);
            if (_current is null || !TokenEquals(_current.Token, token))
            {
                throw new UnauthorizedAccessException("Operator lease is missing, expired, or invalid.");
            }

            _current = _current with { ExpiresAtUtc = now + duration };
            return ToResponse(_current);
        }
    }

    public OperatorLeaseResponse Transfer(string token, string clientName, int durationSeconds)
    {
        string normalizedName = ValidateClientName(clientName);
        TimeSpan duration = ValidateDuration(durationSeconds);
        lock (_syncRoot)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            RemoveExpired(now);
            if (_current is null || !TokenEquals(_current.Token, token))
                throw new UnauthorizedAccessException("Operator lease is missing, expired, or invalid.");
            _current = new OperatorLease(CreateToken(), normalizedName, now + duration);
            ExpirePendingHandoff(now);
            return ToResponse(_current);
        }
    }

    public bool Release(string token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(token);
        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            if (_current is null || !TokenEquals(_current.Token, token))
            {
                return false;
            }

            _current = null;
            ExpirePendingHandoff(timeProvider.GetUtcNow());
            return true;
        }
    }

    public bool IsOwner(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            return _current is not null && TokenEquals(_current.Token, token);
        }
    }

    public OperatorLeaseSummary? GetSummary()
    {
        lock (_syncRoot)
        {
            RemoveExpired(timeProvider.GetUtcNow());
            return _current is null ? null : ToSummary(_current);
        }
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        if (_current?.ExpiresAtUtc <= now)
        {
            _current = null;
            ExpirePendingHandoff(now);
        }

        if (_handoff?.State == OperatorHandoffState.Pending &&
            _handoff.ExpiresAtUtc <= now)
        {
            ExpirePendingHandoff(now);
        }

        if (_handoff?.State != OperatorHandoffState.Pending &&
            _handoff?.RetainUntilUtc <= now)
        {
            _handoff = null;
        }
    }

    private void ExpirePendingHandoff(DateTimeOffset now)
    {
        if (_handoff?.State == OperatorHandoffState.Pending)
        {
            _handoff = _handoff with
            {
                State = OperatorHandoffState.Expired,
                RetainUntilUtc = now.AddSeconds(30)
            };
        }
    }

    private void EnsureCanResolve(string ownerToken, string requestId)
    {
        if (_current is null || !TokenEquals(_current.Token, ownerToken))
        {
            throw new UnauthorizedAccessException(
                "Only the current operator can resolve a handoff request.");
        }

        if (_handoff?.State != OperatorHandoffState.Pending ||
            !string.Equals(_handoff.RequestId, requestId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Operator handoff request is no longer pending.");
        }
    }

    private static string ValidateClientName(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        string normalized = value.Trim();
        if (normalized.Length > 80 || normalized.Any(char.IsControl))
        {
            throw new ArgumentException("Client name must be 1 to 80 printable characters.", nameof(value));
        }

        return normalized;
    }

    private static TimeSpan ValidateDuration(int durationSeconds)
    {
        if (durationSeconds is < MinimumDurationSeconds or > MaximumDurationSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(durationSeconds),
                durationSeconds,
                $"Lease duration must be {MinimumDurationSeconds} to {MaximumDurationSeconds} seconds.");
        }

        return TimeSpan.FromSeconds(durationSeconds);
    }

    private static string CreateToken() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=')
        .Replace('+', '-')
        .Replace('/', '_');

    private static bool TokenEquals(string expected, string actual)
    {
        byte[] expectedBytes = System.Text.Encoding.UTF8.GetBytes(expected);
        byte[] actualBytes = System.Text.Encoding.UTF8.GetBytes(actual);
        return expectedBytes.Length == actualBytes.Length &&
            CryptographicOperations.FixedTimeEquals(expectedBytes, actualBytes);
    }

    private static OperatorLeaseResponse ToResponse(OperatorLease lease) =>
        new(lease.Token, lease.ClientName, lease.ExpiresAtUtc);

    private static OperatorLeaseSummary ToSummary(OperatorLease lease) =>
        new(lease.ClientName, lease.ExpiresAtUtc);

    private static OperatorHandoffSummary ToSummary(OperatorHandoff handoff) =>
        new(
            handoff.RequestId,
            handoff.RequesterClientName,
            handoff.RequestedAtUtc,
            handoff.ExpiresAtUtc,
            handoff.State);
}
