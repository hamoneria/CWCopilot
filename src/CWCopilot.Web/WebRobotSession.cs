using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Web;

public sealed class WebRobotSession(
    IAgentApiClient agent,
    IWebRobotExecutor executor,
    TimeProvider timeProvider) : BackgroundService, IQsoRobotAgentProgressSink
{
    private readonly object _sync = new();
    private CancellationTokenSource? _runCancellation;
    private Task? _runTask;
    private WebRobotRequest? _request;
    private WebRobotStatus _status = new(
        false,
        "idle",
        "INACTIVE",
        "Check the parameters and run the arm preview.",
        0,
        3,
        1,
        0,
        null,
        null,
        null,
        null);

    public WebRobotStatus GetStatus()
    {
        lock (_sync)
        {
            return _status;
        }
    }

    public async Task<WebRobotPreview> PreviewAsync(
        WebRobotRequest request,
        CancellationToken cancellationToken)
    {
        WebRobotPreview preview = WebRobotPolicy.Create(request);
        Task<AgentSettingsResponse> settingsTask = agent.GetSettingsAsync(cancellationToken);
        Task<QsoRobotArmStatus> armTask = agent.GetQsoRobotArmStatusAsync(cancellationToken);
        await Task.WhenAll(settingsTask, armTask).ConfigureAwait(false);
        AgentSettingsResponse settings = await settingsTask.ConfigureAwait(false);
        if (settings.Operator is null)
        {
            throw new InvalidOperationException("Configure the local operator profile first.");
        }
        TransmitBandPolicy.EnsureAllowed(
            settings.Hardware.AllowedTransmitBands,
            new RadioFrequency(preview.FrequencyHz));
        QsoRobotArmStatus arm = await armTask.ConfigureAwait(false);
        if (!arm.CapabilityEnabled)
        {
            throw new InvalidOperationException("The Agent does not allow the bounded QSO robot.");
        }
        return preview;
    }

    public async Task<WebRobotStatus> StartRobotAsync(
        WebRobotRequest request,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(
                request.Confirmation,
                AgentProtocol.QsoRobotArmConfirmation,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException("A separate QSO robot arm confirmation is required.");
        }

        WebRobotPreview preview = await PreviewAsync(request, cancellationToken)
            .ConfigureAwait(false);
        lock (_sync)
        {
            if (_status.Active)
            {
                throw new InvalidOperationException("The QSO robot is already running.");
            }

            _request = request;
            _runCancellation = new CancellationTokenSource();
            _status = new WebRobotStatus(
                true,
                "starting",
                "STARTING",
                preview.InitiateCq
                    ? "After the interlock check, the quiet interval before CQ will begin."
                    : "After the interlock check, continuous listening for incoming CQ will begin.",
                0,
                preview.MaximumCqCalls,
                1,
                0,
                null,
                null,
                null,
                null);
            _runTask = RunCoreAsync(request, _runCancellation.Token);
            return _status;
        }
    }

    public async Task<WebRobotStatus> StopRobotAsync(CancellationToken cancellationToken)
    {
        Task? runTask;
        lock (_sync)
        {
            _runCancellation?.Cancel();
            runTask = _runTask;
        }

        await agent.StopAsync(cancellationToken).ConfigureAwait(false);
        if (runTask is not null)
        {
            try
            {
                await runTask.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // The Agent already accepted STOP; the runner will complete local cleanup separately.
            }
            catch (TimeoutException)
            {
                // Hardware STOP takes priority over delayed UI-runner completion.
            }
        }

        return GetStatus();
    }

    public ValueTask ReportAsync(
        QsoRobotAgentProgress progress,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        lock (_sync)
        {
            WebTransmitPreview? currentTransmission = null;
            bool transmitting = progress.Stage.StartsWith("transmitting", StringComparison.Ordinal);
            if (transmitting &&
                !string.IsNullOrWhiteSpace(progress.TransmitText) &&
                _request is WebRobotRequest request)
            {
                currentTransmission = WebTransmitPolicy.Create(new WebTransmitRequest(
                    progress.TransmitText,
                    request.WordsPerMinute,
                    request.FrequencyHz,
                    request.RfPowerLevel));
            }

            _status = _status with
            {
                Stage = progress.Stage,
                Activity = transmitting ? "TX · TRANSMITTING" : "RX · LISTENING",
                NextAction = DescribeNextAction(progress),
                CqCallsSent = progress.CqCallsSent,
                MaximumCqCalls = progress.MaximumCqCalls,
                CqCycleNumber = progress.CqCycleNumber,
                TotalTransmissions = progress.TotalTransmissions,
                DeadlineUtc = progress.DeadlineUtc,
                CurrentTransmission = currentTransmission
            };
        }
        return ValueTask.CompletedTask;
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (GetStatus().Active)
        {
            await StopRobotAsync(cancellationToken).ConfigureAwait(false);
        }
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
    }

    private async Task RunCoreAsync(WebRobotRequest request, CancellationToken cancellationToken)
    {
        QsoRobotAuditJournal? journal = null;
        try
        {
            DateTimeOffset startedAtUtc = timeProvider.GetUtcNow();
            journal = await QsoRobotAuditJournal.CreateAsync(
                    Path.Combine(AppContext.BaseDirectory, "local", "diagnostics"),
                    startedAtUtc,
                    cancellationToken)
                .ConfigureAwait(false);
            QsoRobotAgentRunResult result = await executor.RunAsync(
                    new QsoRobotAgentRunOptions(
                        request.FrequencyHz,
                        request.RfPowerLevel,
                        request.WordsPerMinute,
                        request.SessionDurationSeconds,
                        request.InitiateCq,
                        request.MaximumCqCalls,
                        request.QuietSeconds,
                        request.ReplyWaitSeconds,
                        request.CycleListenSeconds,
                        ContinueAfterCompletedQso: true),
                    journal,
                    this,
                    cancellationToken)
                .ConfigureAwait(false);
            await journal.AppendResultAsync(result, CancellationToken.None).ConfigureAwait(false);
            lock (_sync)
            {
                _status = _status with
                {
                    Active = false,
                    Stage = "finished",
                    Activity = result.Completed ? "COMPLETED" : "RX · PASSIVE LISTENING",
                    NextAction = result.Completed
                        ? "The QSO completed and was written to ADIF."
                        : "Auto-TX is disarmed; check the outcome and remaining RX.",
                    Outcome = result.Outcome,
                    Error = null,
                    DeadlineUtc = null,
                    CurrentTransmission = null
                };
            }
        }
        catch (OperationCanceledException)
        {
            SetStopped("stopped", null);
        }
        catch (Exception exception) when (
            exception is HttpRequestException or InvalidOperationException or IOException)
        {
            SetStopped("error", exception.Message);
        }
        finally
        {
            if (journal is not null)
            {
                await journal.DisposeAsync().ConfigureAwait(false);
            }
            lock (_sync)
            {
                _runCancellation?.Dispose();
                _runCancellation = null;
                _runTask = null;
                _request = null;
            }
        }
    }

    private void SetStopped(string outcome, string? error)
    {
        lock (_sync)
        {
            _status = _status with
            {
                Active = false,
                Stage = "finished",
                Activity = "STOPPED",
                NextAction = "The session is inactive; the radio has returned to safe RX.",
                Outcome = outcome,
                Error = error,
                DeadlineUtc = null,
                CurrentTransmission = null
            };
        }
    }

    private static string DescribeNextAction(QsoRobotAgentProgress progress) => progress.Stage switch
    {
        "quiet_guard" or "patrol_listening" or "activity_patrol_listening" =>
            "Listen to the channel; after silence, proceed to the next CQ.",
        "transmitting_cq" => "Return to RX after TX and wait for an addressed reply.",
        "awaiting_reply" => "Start a QSO on reply; otherwise continue the CQ/RX plan.",
        "correspondent_detected" => "Prepare the standard exchange.",
        "transmitting_answer" or "transmitting_exchange" =>
            "Receive the correspondent's next phase after TX.",
        "awaiting_remote_exchange" => "Receive RST and prepare the closing message.",
        "transmitting_closing" => "Write ADIF after TX and return to RX.",
        "qso_completed_listening" => "The QSO is logged; listen to the channel again.",
        _ => progress.Stage
    };
}
