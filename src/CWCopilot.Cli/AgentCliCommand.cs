using System.Globalization;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Cli;

public static class AgentCliCommand
{
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        IAgentApiClient? client = null,
        CancellationToken cancellationToken = default)
    {
        if (args.Count < 2)
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        if (!TryParseArguments(args, out int commandArgumentCount, out Uri baseAddress))
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        using HttpClient? httpClient = client is null ? new HttpClient() : null;
        IAgentApiClient apiClient = client ?? new AgentApiClient(
            httpClient!,
            baseAddress,
            clientInstance: $"cli-{Guid.NewGuid().ToString("N")[..6]}");
        try
        {
            if (commandArgumentCount >= 3 && (args[1].Equals("session", StringComparison.OrdinalIgnoreCase) ||
                args[1].Equals("robot", StringComparison.OrdinalIgnoreCase) &&
                (args[2].Equals("qso", StringComparison.OrdinalIgnoreCase) || args[2].Equals("cq", StringComparison.OrdinalIgnoreCase) ||
                 args[2].Equals("ai", StringComparison.OrdinalIgnoreCase))) && apiClient is IAgentStationSessionClient)
            {
                AgentHealthResponse health = await apiClient.GetHealthAsync(cancellationToken).ConfigureAwait(false);
                if (health.Capabilities?.Contains(AgentCapability.StationSession, StringComparer.Ordinal) == true)
                    return await StationSessionCliCommand.RunAsync(apiClient, args, commandArgumentCount, output, cancellationToken).ConfigureAwait(false);
                if (args[1].Equals("session", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Обновите сервер для общей сессии станции.");
            }
            if (commandArgumentCount == 2 &&
                args[1].Equals("health", StringComparison.OrdinalIgnoreCase))
            {
                AgentHealthResponse health = await apiClient.GetHealthAsync(cancellationToken)
                    .ConfigureAwait(false);
                await output.WriteLineAsync(
                        $"Agent: {health.Status}, protocol {health.ProtocolVersion}, " +
                        $"service {health.ServiceVersion}")
                    .ConfigureAwait(false);
                await output.WriteLineAsync($"Started UTC: {health.StartedAtUtc:O}")
                    .ConfigureAwait(false);
                return 0;
            }

            if (commandArgumentCount == 2 &&
                args[1].Equals("status", StringComparison.OrdinalIgnoreCase))
            {
                AgentStatusResponse status = await apiClient.GetStatusAsync(cancellationToken)
                    .ConfigureAwait(false);
                await WriteStatusAsync(output, status).ConfigureAwait(false);
                return 0;
            }

            if (commandArgumentCount == 2 &&
                args[1].Equals("stop", StringComparison.OrdinalIgnoreCase))
            {
                StopResponse stop = await apiClient.StopAsync(cancellationToken).ConfigureAwait(false);
                await output.WriteLineAsync(
                        stop.Accepted
                            ? $"STOP accepted by Agent, status revision {stop.StatusRevision}."
                            : "The Agent rejected STOP.")
                    .ConfigureAwait(false);
                return stop.Accepted ? 0 : 5;
            }

            if (commandArgumentCount == 2 &&
                args[1].Equals("watch", StringComparison.OrdinalIgnoreCase))
            {
                await output.WriteLineAsync("Agent event stream. Press Ctrl+C to stop watching.")
                    .ConfigureAwait(false);
                await foreach (AgentEvent agentEvent in apiClient.WatchEventsAsync(cancellationToken)
                    .ConfigureAwait(false))
                {
                    if (agentEvent.DecodedCw is not null)
                    {
                        await output.WriteLineAsync(
                                $"[{agentEvent.TimestampUtc:HH:mm:ss.fff}] CW: " +
                                $"{agentEvent.DecodedCw.Text} " +
                                $"({agentEvent.DecodedCw.ToneFrequencyHz:F0} Hz, " +
                                $"{agentEvent.DecodedCw.WordsPerMinute:F1} WPM)")
                            .ConfigureAwait(false);
                    }
                    else
                    {
                        await output.WriteLineAsync(
                                $"[{agentEvent.TimestampUtc:HH:mm:ss.fff}] #{agentEvent.Sequence} " +
                                $"{agentEvent.Type}: {agentEvent.Message}")
                            .ConfigureAwait(false);
                    }
                }

                return 0;
            }

            if (commandArgumentCount >= 3 &&
                args[1].Equals("robot", StringComparison.OrdinalIgnoreCase) &&
                (args[2].Equals("qso", StringComparison.OrdinalIgnoreCase) ||
                 args[2].Equals("cq", StringComparison.OrdinalIgnoreCase)))
            {
                return await RunQsoRobotAsync(
                        apiClient,
                        args,
                        commandArgumentCount,
                        output,
                        initiateCq: args[2].Equals("cq", StringComparison.OrdinalIgnoreCase),
                        persistAudit: client is null,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }

            if (commandArgumentCount >= 3 &&
                args[1].Equals("robot", StringComparison.OrdinalIgnoreCase) &&
                args[2].Equals("ai", StringComparison.OrdinalIgnoreCase))
            {
                return await AiRobotAgentCommand.RunAsync(
                        apiClient,
                        args,
                        commandArgumentCount,
                        output,
                        persistAudit: client is null,
                        cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }

            if (commandArgumentCount >= 3 &&
                args[1].Equals("robot", StringComparison.OrdinalIgnoreCase) &&
                args[2].Equals("send-test", StringComparison.OrdinalIgnoreCase))
            {
                return await QsoRobotTransmitTestCommand.RunAsync(
                        apiClient,
                        args,
                        commandArgumentCount,
                        output,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            if (commandArgumentCount >= 3 &&
                args[1].Equals("radio", StringComparison.OrdinalIgnoreCase))
            {
                if (args[2].Equals("configure", StringComparison.OrdinalIgnoreCase))
                {
                    return await RunConfigureReceiveAsync(
                            apiClient,
                            args,
                            commandArgumentCount,
                            output,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                if (commandArgumentCount != 3)
                {
                    return await WriteUsageAsync(output).ConfigureAwait(false);
                }

                return await RunRadioAsync(apiClient, args[2], output, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (commandArgumentCount == 3 &&
                args[1].Equals("audio", StringComparison.OrdinalIgnoreCase))
            {
                return await RunAudioAsync(apiClient, args[2], output, cancellationToken)
                    .ConfigureAwait(false);
            }

            return await WriteUsageAsync(output).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await output.WriteLineAsync("The Agent operation was stopped by the user.")
                .ConfigureAwait(false);
            return 130;
        }
        catch (HttpRequestException exception)
        {
            await output.WriteLineAsync($"Agent is unavailable: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }
        catch (InvalidDataException exception)
        {
            await output.WriteLineAsync($"Invalid Agent response: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await output.WriteLineAsync(
                    $"Local settings are unavailable: " +
                    DiagnosticTextSanitizer.Sanitize(exception.Message))
                .ConfigureAwait(false);
            return 5;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            await output.WriteLineAsync($"Robot session did not start: {exception.Message}")
                .ConfigureAwait(false);
            return 5;
        }
    }

    private static async Task<int> RunQsoRobotAsync(
        IAgentApiClient client,
        IReadOnlyList<string> args,
        int argumentCount,
        TextWriter output,
        bool initiateCq,
        bool persistAudit,
        CancellationToken cancellationToken)
    {
        long? frequencyHz = null;
        int power = AgentProtocol.DefaultRfPowerLevel;
        int wordsPerMinute = 20;
        int seconds = initiateCq ? 3_600 : 180;
        int maximumCqCalls = 3;
        int quietSeconds = 60;
        int replySeconds = 25;
        int cycleSeconds = 300;
        int maximumTransmissions = AgentProtocol.MaximumCqRobotTransmissionsPerSession;
        string? confirmation = null;
        for (int index = 3; index < argumentCount; index += 2)
        {
            if (index + 1 >= argumentCount)
            {
                return await WriteUsageAsync(output).ConfigureAwait(false);
            }

            string name = args[index];
            string value = args[index + 1];
            if (name.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedFrequency))
            {
                frequencyHz = parsedFrequency;
            }
            else if (name.Equals("--power", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedPower))
            {
                power = parsedPower;
            }
            else if (name.Equals("--wpm", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedWpm))
            {
                wordsPerMinute = parsedWpm;
            }
            else if (name.Equals("--seconds", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedSeconds))
            {
                seconds = parsedSeconds;
            }
            else if (name.Equals("--confirm", StringComparison.OrdinalIgnoreCase))
            {
                confirmation = value;
            }
            else if (initiateCq &&
                name.Equals("--calls", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedCalls))
            {
                maximumCqCalls = parsedCalls;
            }
            else if (initiateCq &&
                name.Equals("--quiet-seconds", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedQuiet))
            {
                quietSeconds = parsedQuiet;
            }
            else if (initiateCq &&
                name.Equals("--reply-seconds", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedReply))
            {
                replySeconds = parsedReply;
            }
            else if (initiateCq &&
                name.Equals("--cycle-seconds", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedCycle))
            {
                cycleSeconds = parsedCycle;
            }
            else if (initiateCq &&
                name.Equals("--max-tx", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedMaximumTx))
            {
                maximumTransmissions = parsedMaximumTx;
            }
            else
            {
                return await WriteUsageAsync(output).ConfigureAwait(false);
            }
        }

        if (frequencyHz is null ||
            !string.Equals(
                confirmation,
                AgentProtocol.QsoRobotArmConfirmation,
                StringComparison.Ordinal))
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                initiateCq
                    ? "WARNING: CQ robot will start real TX after the quiet window. STOP is available without a lease."
                    : "WARNING: QSO robot with real TX was requested. STOP is available without a lease.")
            .ConfigureAwait(false);
        QsoRobotAuditJournal? auditJournal = null;
        if (persistAudit)
        {
            auditJournal = await QsoRobotAuditJournal.CreateAsync(
                    Path.Combine(Environment.CurrentDirectory, "local", "diagnostics"),
                    DateTimeOffset.UtcNow,
                    cancellationToken)
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"Private metadata-only audit: {Path.GetFileName(auditJournal.Path)}")
                .ConfigureAwait(false);
        }

        QsoRobotAgentRunResult result;
        await using (auditJournal)
        {
            QsoRobotProgressAuditSink progress = new(output, auditJournal);
            QsoRobotAgentRunner runner = new(client, TimeProvider.System, progress, progress);
            result = await runner.RunAsync(
                    new QsoRobotAgentRunOptions(
                        frequencyHz.Value,
                        power,
                        wordsPerMinute,
                        seconds,
                        initiateCq,
                        maximumCqCalls,
                        quietSeconds,
                        replySeconds,
                        cycleSeconds,
                        maximumTransmissions),
                    cancellationToken)
                .ConfigureAwait(false);
            if (auditJournal is not null)
            {
                await auditJournal.AppendResultAsync(result, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }

        bool passiveReceive = result.Outcome is
            "session_timeout" or "transmission_limit_reached" or "attempt_limit";
        await output.WriteLineAsync(
                passiveReceive
                    ? $"QSO-robot outcome: {result.Outcome}; phase {result.FinalPhase}. " +
                        "Auto-TX is disarmed; passive RX continues."
                    : $"QSO robot outcome: {result.Outcome}; phase {result.FinalPhase}. STOP completed.")
            .ConfigureAwait(false);
        return result.Completed || passiveReceive ? 0 : 8;
    }

    private static bool TryParseArguments(
        IReadOnlyList<string> args,
        out int commandArgumentCount,
        out Uri baseAddress)
    {
        baseAddress = AgentApiClient.DefaultBaseAddress;
        commandArgumentCount = args.Count;
        if (args.Count < 2)
        {
            return false;
        }

        if (args.Count < 4 || !args[^2].Equals("--url", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!Uri.TryCreate(args[^1], UriKind.Absolute, out baseAddress!) ||
            baseAddress.Scheme is not ("http" or "https"))
        {
            return false;
        }

        commandArgumentCount -= 2;
        return commandArgumentCount >= 2;
    }

    private static async Task<int> RunRadioAsync(
        IAgentApiClient client,
        string operation,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        bool isConnect = operation.Equals("connect", StringComparison.OrdinalIgnoreCase);
        bool isRefresh = operation.Equals("refresh", StringComparison.OrdinalIgnoreCase);
        bool isDisconnect = operation.Equals("disconnect", StringComparison.OrdinalIgnoreCase);
        if (!isConnect && !isRefresh && !isDisconnect)
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest("CWCopilot CLI", RequestedDurationSeconds: 30),
                cancellationToken)
            .ConfigureAwait(false);
        AgentStatusResponse status;
        try
        {
            if (isConnect)
            {
                status = await client.ConnectRadioAsync(lease.LeaseToken, cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (isRefresh)
            {
                status = await client.RefreshRadioAsync(lease.LeaseToken, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                status = await client.DisconnectRadioAsync(lease.LeaseToken, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            await client.ReleaseLeaseAsync(lease.LeaseToken, CancellationToken.None)
                .ConfigureAwait(false);
        }

        status = status with { OperatorLease = null };
        await WriteStatusAsync(output, status).ConfigureAwait(false);
        bool expectedState = isDisconnect
            ? status.Radio.ConnectionState is AgentDeviceConnectionState.Disconnected or
                AgentDeviceConnectionState.NotConfigured
            : status.Radio.ConnectionState == AgentDeviceConnectionState.Connected;
        if (!expectedState)
        {
            await output.WriteLineAsync(
                    $"Radio is not ready: {status.Radio.LastError ?? status.Radio.ConnectionState.ToString()}")
                .ConfigureAwait(false);
            return 6;
        }

        return 0;
    }

    private static async Task<int> RunAudioAsync(
        IAgentApiClient client,
        string operation,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        bool isStart = operation.Equals("start", StringComparison.OrdinalIgnoreCase);
        bool isStop = operation.Equals("stop", StringComparison.OrdinalIgnoreCase);
        if (!isStart && !isStop)
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest("CWCopilot CLI", RequestedDurationSeconds: 30),
                cancellationToken)
            .ConfigureAwait(false);
        AgentStatusResponse status;
        try
        {
            status = isStart
                ? await client.StartAudioMonitorAsync(lease.LeaseToken, cancellationToken)
                    .ConfigureAwait(false)
                : await client.StopAudioMonitorAsync(lease.LeaseToken, cancellationToken)
                    .ConfigureAwait(false);
        }
        finally
        {
            await client.ReleaseLeaseAsync(lease.LeaseToken, CancellationToken.None)
                .ConfigureAwait(false);
        }

        status = status with { OperatorLease = null };
        await WriteStatusAsync(output, status).ConfigureAwait(false);
        bool expectedState = isStart
            ? status.Audio.ConnectionState == AgentDeviceConnectionState.Connected &&
                status.Audio.IsMonitoring
            : !status.Audio.IsMonitoring;
        if (!expectedState)
        {
            await output.WriteLineAsync(
                    $"Audio monitor is not ready: " +
                    $"{status.Audio.LastError ?? status.Audio.ConnectionState.ToString()}")
                .ConfigureAwait(false);
            return 7;
        }

        return 0;
    }

    private static async Task<int> RunConfigureReceiveAsync(
        IAgentApiClient client,
        IReadOnlyList<string> args,
        int argumentCount,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        long? frequencyHz = null;
        AgentRadioMode? mode = null;
        byte filter = 1;
        int squelch = 0;
        for (int index = 3; index < argumentCount; index += 2)
        {
            if (index + 1 >= argumentCount)
            {
                return await WriteUsageAsync(output).ConfigureAwait(false);
            }

            string name = args[index];
            string value = args[index + 1];
            if (name.Equals("--frequency-hz", StringComparison.OrdinalIgnoreCase) &&
                long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long parsedFrequency))
            {
                frequencyHz = parsedFrequency;
            }
            else if (name.Equals("--mode", StringComparison.OrdinalIgnoreCase) &&
                Enum.TryParse(value, ignoreCase: true, out AgentRadioMode parsedMode))
            {
                mode = parsedMode;
            }
            else if (name.Equals("--filter", StringComparison.OrdinalIgnoreCase) &&
                byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out byte parsedFilter))
            {
                filter = parsedFilter;
            }
            else if (name.Equals("--squelch", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedSquelch))
            {
                squelch = parsedSquelch;
            }
            else
            {
                return await WriteUsageAsync(output).ConfigureAwait(false);
            }
        }

        if (frequencyHz is null || mode is null)
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        ConfigureReceiveRequest request = new(frequencyHz.Value, mode.Value, filter, squelch);
        OperatorLeaseResponse lease = await client.AcquireLeaseAsync(
                new AcquireOperatorLeaseRequest("CWCopilot CLI", RequestedDurationSeconds: 30),
                cancellationToken)
            .ConfigureAwait(false);
        AgentStatusResponse status;
        try
        {
            status = await client.ConfigureReceiveAsync(
                    lease.LeaseToken,
                    request,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await client.ReleaseLeaseAsync(lease.LeaseToken, CancellationToken.None)
                .ConfigureAwait(false);
        }

        status = status with { OperatorLease = null };
        await WriteStatusAsync(output, status).ConfigureAwait(false);
        bool configured = status.Radio.ConnectionState == AgentDeviceConnectionState.Connected &&
            status.Radio.FrequencyHz == request.FrequencyHz &&
            status.Radio.Mode?.Equals(request.Mode.ToString(), StringComparison.Ordinal) == true;
        if (!configured)
        {
            await output.WriteLineAsync(
                    $"Receiver is not configured: " +
                    $"{status.Radio.LastError ?? status.Radio.ConnectionState.ToString()}")
                .ConfigureAwait(false);
            return 6;
        }

        return 0;
    }

    private static async Task WriteStatusAsync(TextWriter output, AgentStatusResponse status)
    {
        await output.WriteLineAsync(
                $"Agent protocol {status.ProtocolVersion}, revision {status.Revision}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"Mode: {status.RunMode}; activity: {status.Activity}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"Radio: {status.Radio.ConnectionState}; model {status.Radio.Model ?? "-"}; " +
                $"frequency {status.Radio.FrequencyHz?.ToString(CultureInfo.InvariantCulture) ?? "-"} Hz; " +
                $"mode {status.Radio.Mode ?? "-"}; TX {status.Radio.IsTransmitting}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"Audio: {status.Audio.ConnectionState}; monitoring {status.Audio.IsMonitoring}; " +
                $"input {status.Audio.InputDisplayName ?? "-"}")
            .ConfigureAwait(false);
        if (status.Audio.SignalRmsDbfs is double rms &&
            status.Audio.SignalPeakDbfs is double peak)
        {
            await output.WriteLineAsync($"Audio level: RMS {rms:F1} dBFS; peak {peak:F1} dBFS")
                .ConfigureAwait(false);
        }
        await output.WriteLineAsync(
                status.OperatorLease is null
                    ? "Active operator: none"
                    : $"Active operator: {status.OperatorLease.ClientName} " +
                        $"until {status.OperatorLease.ExpiresAtUtc:O}")
            .ConfigureAwait(false);
    }

    private static async Task<int> WriteUsageAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: agent <health|status|stop|watch|radio connect|radio refresh|radio disconnect|" +
                "radio configure --frequency-hz <Hz> --mode <mode> [--filter 1] [--squelch 0]|" +
                "audio start|audio stop|robot send-test --frequency-hz <Hz> --text <message> " +
                "--confirm QSO_ROBOT_TX_ARM [--power 0-255] [--wpm 6-48]|" +
                "robot qso --frequency-hz <Hz> --confirm QSO_ROBOT_TX_ARM " +
                "[--power 0-255] [--wpm 6-48] [--seconds 30-28800]> " +
                 "|robot cq --frequency-hz <Hz> --confirm QSO_ROBOT_TX_ARM " +
                 "[--power 0-255] [--wpm 6-48] [--seconds 30-28800] " +
                 "[--calls 1-3] [--quiet-seconds 0-3600] [--reply-seconds 5-120] " +
                 "[--cycle-seconds 5-7200] [--max-tx 1-60] " +
                 "|robot ai --frequency-hz <Hz> --remote-call <call> " +
                 "--confirm AI_ROBOT_TX_AUTHORIZED [--power 0-255] [--wpm 6-48] " +
                 "[--seconds 30-240] [--messages 1-3] " +
                 "[--url <http(s)://host:port>].")
            .ConfigureAwait(false);
        return 2;
    }
}
