using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Web;

public sealed class WebOperatorSession(
    IAgentApiClient agent,
    ILogger<WebOperatorSession> logger) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string _clientName =
        $"CWCopilot Web · {Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
    private string? _leaseToken;
    private DateTimeOffset? _expiresAtUtc;
    private bool _ownsReceive;
    private bool _ownsTransmission;
    private volatile bool _robotActive;
    private string? _handoffClaimToken;
    private OperatorHandoffState? _handoffState;

    public WebControlStatus GetStatus() =>
        new(_leaseToken is not null, _clientName, _expiresAtUtc, _handoffState);

    public async Task<WebControlStatus> AcquireAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_leaseToken is null)
            {
                OperatorLeaseResponse lease = await agent.AcquireLeaseAsync(
                        new AcquireOperatorLeaseRequest(_clientName, 120),
                        cancellationToken)
                    .ConfigureAwait(false);
                _leaseToken = lease.LeaseToken;
                _expiresAtUtc = lease.ExpiresAtUtc;
                _handoffClaimToken = null;
                _handoffState = null;
                WebLog.LeaseAcquired(logger);
            }

            return GetStatus();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WebControlStatus> ReleaseAsync(CancellationToken cancellationToken)
    {
        RequireRobotIdle();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_leaseToken is string token)
            {
                await agent.ReleaseLeaseAsync(token, cancellationToken).ConfigureAwait(false);
            }

            _leaseToken = null;
            _expiresAtUtc = null;
            _ownsReceive = false;
            _handoffClaimToken = null;
            _handoffState = null;
            WebLog.LeaseReleased(logger);
            return GetStatus();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WebControlStatus> RequestHandoffAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_leaseToken is not null)
            {
                throw new InvalidOperationException("Web client already has operator control.");
            }

            OperatorHandoffTicket ticket = await agent.RequestOperatorHandoffAsync(
                    new RequestOperatorHandoffRequest(_clientName, 120),
                    cancellationToken)
                .ConfigureAwait(false);
            _handoffClaimToken = ticket.ClaimToken;
            _handoffState = ticket.Handoff.State;
            WebLog.HandoffRequested(logger);
            return GetStatus();
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<OperatorHandoffSummary> ApproveHandoffAsync(
        string requestId,
        CancellationToken cancellationToken) =>
        ResolveHandoffAsync(requestId, approve: true, cancellationToken);

    public Task<OperatorHandoffSummary> DenyHandoffAsync(
        string requestId,
        CancellationToken cancellationToken) =>
        ResolveHandoffAsync(requestId, approve: false, cancellationToken);

    public async Task<AgentStatusResponse> StartReceiveAsync(
        WebReceiveRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireRobotIdle();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string token = RequireLeaseToken();
            await agent.ConnectRadioAsync(token, cancellationToken).ConfigureAwait(false);
            await agent.ConfigureReceiveAsync(
                    token,
                    new ConfigureReceiveRequest(
                        request.FrequencyHz,
                        request.Mode,
                        SquelchLevel: request.SquelchLevel),
                    cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse status = await agent.StartAudioMonitorAsync(token, cancellationToken)
                .ConfigureAwait(false);
            _ownsReceive = true;
            WebLog.ReceiveStarted(
                logger,
                request.FrequencyHz,
                request.Mode);
            return status;
        }
        catch
        {
            _ownsReceive = false;
            await TryEmergencyStopAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AgentStatusResponse> StopReceiveAsync(CancellationToken cancellationToken)
    {
        RequireRobotIdle();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireLeaseToken();
            await agent.StopAsync(cancellationToken).ConfigureAwait(false);
            _ownsReceive = false;
            WebLog.ReceiveStopped(logger);
            return await agent.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WebTransmitPreview> PreviewTransmitAsync(
        WebTransmitRequest request,
        CancellationToken cancellationToken)
    {
        WebTransmitPreview preview = WebTransmitPolicy.Create(request);
        AgentSettingsResponse settings = await agent.GetSettingsAsync(cancellationToken)
            .ConfigureAwait(false);
        if (settings.Operator is null)
        {
            throw new InvalidOperationException("Configure the operator profile first.");
        }
        TransmitBandPolicy.EnsureAllowed(
            settings.Hardware.AllowedTransmitBands,
            new RadioFrequency(preview.FrequencyHz));
        TransmitPowerLimitPolicy.EnsureWithinLimit(
            settings.Hardware.AllowedTransmitBands,
            settings.Hardware.TransmitBandPowerLimits?.ToDictionary(
                static limit => limit.BandName,
                static limit => limit.MaximumRfPowerLevel,
                StringComparer.OrdinalIgnoreCase),
            new RadioFrequency(preview.FrequencyHz),
            preview.RfPowerLevel);
        return preview;
    }

    public async Task<SendCwResponse> TransmitAsync(
        WebTransmitRequest request,
        CancellationToken cancellationToken)
    {
        RequireRobotIdle();
        if (!request.Confirmed)
        {
            throw new InvalidOperationException("The operator did not confirm transmission.");
        }

        WebTransmitPreview preview = await PreviewTransmitAsync(request, cancellationToken)
            .ConfigureAwait(false);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using CancellationTokenSource transmitTimeout =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            transmitTimeout.CancelAfter(
                TimeSpan.FromSeconds(preview.DurationSeconds + 20));
            CancellationToken transmitToken = transmitTimeout.Token;
            string token = RequireLeaseToken();
            AgentStatusResponse before = await agent.GetStatusAsync(transmitToken)
                .ConfigureAwait(false);
            bool resumeReceive = before.Audio.IsMonitoring;
            bool disconnectAfter = before.Radio.ConnectionState !=
                AgentDeviceConnectionState.Connected;
            _ownsTransmission = true;
            await agent.ConnectRadioAsync(token, transmitToken).ConfigureAwait(false);
            try
            {
                SendCwResponse response = await agent.SendCwAsync(
                        token,
                        new SendCwRequest(
                            preview.Text,
                            preview.WordsPerMinute,
                            preview.FrequencyHz,
                            preview.RfPowerLevel,
                            AgentProtocol.ManualCwConfirmation),
                        transmitToken)
                    .ConfigureAwait(false);
                if (!response.Accepted || !response.RadioStateRestored)
                {
                    throw new InvalidOperationException(
                        "The Agent did not confirm TX-to-RX transition and complete radio restoration.");
                }

                if (resumeReceive)
                {
                    await agent.StartAudioMonitorAsync(token, transmitToken)
                        .ConfigureAwait(false);
                    _ownsReceive = true;
                }
                WebLog.TransmitCompleted(logger, response.CharacterCount);
                return response;
            }
            finally
            {
                if (disconnectAfter)
                {
                    await agent.DisconnectRadioAsync(token, CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }
        }
        catch
        {
            _ownsReceive = false;
            if (_ownsTransmission)
            {
                await TryEmergencyStopAsync().ConfigureAwait(false);
            }
            throw;
        }
        finally
        {
            _ownsTransmission = false;
            _gate.Release();
        }
    }

    public async Task AppendCompletedQsoAsync(
        WebCompletedQso completed,
        long frequencyHz,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(completed);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string token = RequireLeaseToken();
            await agent.AppendQsoLogAsync(
                    token,
                    new AppendQsoLogRequest(
                        completed.StartedAtUtc,
                        completed.Callsign,
                        frequencyHz,
                        completed.RstSent,
                        completed.RstReceived),
                    cancellationToken)
                .ConfigureAwait(false);
            WebLog.QsoLogged(logger);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task<QsoRobotAgentRunResult> RunRobotAsync(
        QsoRobotAgentRunOptions options,
        IQsoRobotAgentAuditSink auditSink,
        IQsoRobotAgentProgressSink progressSink,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string token = RequireLeaseToken();
            _robotActive = true;
            _ownsTransmission = true;
            QsoRobotAgentRunner runner = new(agent, TimeProvider.System, auditSink, progressSink);
            QsoRobotAgentRunResult result = await runner.RunAsync(
                    options with { ExistingLeaseToken = token },
                    cancellationToken)
                .ConfigureAwait(false);
            _ownsReceive = result.Outcome is
                "session_timeout" or "transmission_limit_reached" or "attempt_limit";
            return result;
        }
        finally
        {
            _robotActive = false;
            _ownsTransmission = false;
            _gate.Release();
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_ownsReceive || _ownsTransmission)
            {
                await agent.StopAsync(cancellationToken).ConfigureAwait(false);
                _ownsReceive = false;
            }

            await ReleaseAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // The lease remains time-limited and will expire on the Agent.
        }

        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false);
            await _gate.WaitAsync(stoppingToken).ConfigureAwait(false);
            try
            {
                if (_handoffClaimToken is string claimToken)
                {
                    try
                    {
                        OperatorHandoffClaimResponse claim =
                            await agent.ClaimOperatorHandoffAsync(claimToken, stoppingToken)
                                .ConfigureAwait(false);
                        _handoffState = claim.State;
                        if (claim.State == OperatorHandoffState.Approved && claim.Lease is not null)
                        {
                            _leaseToken = claim.Lease.LeaseToken;
                            _expiresAtUtc = claim.Lease.ExpiresAtUtc;
                            _handoffClaimToken = null;
                            WebLog.HandoffClaimed(logger);
                        }
                        else if (claim.State is OperatorHandoffState.Denied or
                                 OperatorHandoffState.Expired)
                        {
                            _handoffClaimToken = null;
                        }
                    }
                    catch (HttpRequestException)
                    {
                        // A network failure does not expose the claim token and allows the next poll.
                    }
                }

                if (_leaseToken is string token &&
                    (_expiresAtUtc is null ||
                     _expiresAtUtc.Value <= DateTimeOffset.UtcNow.AddSeconds(60)))
                {
                    try
                    {
                        OperatorLeaseResponse lease = await agent.RenewLeaseAsync(
                                token,
                                new RenewOperatorLeaseRequest(120),
                                stoppingToken)
                            .ConfigureAwait(false);
                        _expiresAtUtc = lease.ExpiresAtUtc;
                    }
                    catch (HttpRequestException)
                    {
                        _leaseToken = null;
                        _expiresAtUtc = null;
                        _ownsReceive = false;
                    }
                }
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private async Task<OperatorHandoffSummary> ResolveHandoffAsync(
        string requestId,
        bool approve,
        CancellationToken cancellationToken)
    {
        RequireRobotIdle();
        if (string.IsNullOrWhiteSpace(requestId))
        {
            throw new InvalidOperationException("Handoff request id is missing.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string token = RequireLeaseToken();
            ResolveOperatorHandoffRequest request = new(requestId);
            OperatorHandoffSummary result = approve
                ? await agent.ApproveOperatorHandoffAsync(token, request, cancellationToken)
                    .ConfigureAwait(false)
                : await agent.DenyOperatorHandoffAsync(token, request, cancellationToken)
                    .ConfigureAwait(false);
            if (approve)
            {
                _leaseToken = null;
                _expiresAtUtc = null;
                _ownsReceive = false;
            }

            WebLog.HandoffResolved(
                logger,
                approve ? "approved" : "denied");

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private string RequireLeaseToken() => _leaseToken ?? throw new InvalidOperationException(
        "Web client must take operator control before changing RX.");

    private void RequireRobotIdle()
    {
        if (_robotActive)
        {
            throw new InvalidOperationException(
                "Stop the active QSO robot with STOP first.");
        }
    }

    private async Task TryEmergencyStopAsync()
    {
        try
        {
            await agent.StopAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // The original RX startup failure is more important than a secondary restore failure.
        }
    }
}

public sealed record WebControlStatus(
    bool HasControl,
    string ClientName,
    DateTimeOffset? ExpiresAtUtc,
    OperatorHandoffState? RequestedHandoffState);
