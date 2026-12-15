using System.Globalization;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.Cli;

/// <summary>Командная строка управляет тем же движком станции, что окно оператора.</summary>
public static class StationSessionCliCommand
{
    public static async Task<int> RunAsync(IAgentApiClient agent, IReadOnlyList<string> args, int argumentCount,
        TextWriter output, CancellationToken cancellationToken = default)
    {
        if (agent is not IAgentStationSessionClient sessions)
            throw new InvalidOperationException("Сервер не поддерживает общую сессию. Обновите сервер станции.");
        bool saved = args[1].Equals("session", StringComparison.OrdinalIgnoreCase);
        if (saved && argumentCount == 3 && args[2].Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            await WriteStateAsync(output, await sessions.GetStationSessionAsync(cancellationToken).ConfigureAwait(false)).ConfigureAwait(false);
            return 0;
        }
        if (saved && argumentCount == 3 && args[2].Equals("pause", StringComparison.OrdinalIgnoreCase))
        {
            await sessions.PauseStationSessionAsync(new(), cancellationToken).ConfigureAwait(false);
            return await WaitAsync(sessions, output, cancellationToken).ConfigureAwait(false);
        }
        string mode = saved && argumentCount >= 4 && args[2].Equals("start", StringComparison.OrdinalIgnoreCase) ? args[3] : args[2];
        bool ai = mode.Equals("ai", StringComparison.OrdinalIgnoreCase);
        if (!ai && !mode.Equals("qso", StringComparison.OrdinalIgnoreCase) && !mode.Equals("cq", StringComparison.OrdinalIgnoreCase))
            return await UsageAsync(output).ConfigureAwait(false);
        StationSessionSnapshot before = await sessions.GetStationSessionAsync(cancellationToken).ConfigureAwait(false);
        StationAutomationSettings settings = before.Automation ?? new(0);
        bool confirmed = false;
        if (saved)
        {
            if (argumentCount != 5 || args[4] != "--confirm-tx") return await UsageAsync(output).ConfigureAwait(false);
            confirmed = true;
        }
        else
        {
            settings = settings with { InitiateCq = mode.Equals("cq", StringComparison.OrdinalIgnoreCase) };
            for (int index = 3; index < argumentCount; index += 2)
            {
                if (index + 1 >= argumentCount) return await UsageAsync(output).ConfigureAwait(false);
                string value = args[index + 1];
                string key = args[index].ToLowerInvariant();
                if (key == "--confirm")
                {
                    confirmed = value == (ai ? AiRobotAgentCommand.Confirmation : AgentProtocol.QsoRobotArmConfirmation);
                    continue;
                }
                if (key == "--remote-call" && ai) { settings = settings with { RemoteCallsign = value }; continue; }
                if (!long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long number)) return await UsageAsync(output).ConfigureAwait(false);
                if (key == "--frequency-hz") { settings = settings with { FrequencyHz = number }; continue; }
                if (number > int.MaxValue) return await UsageAsync(output).ConfigureAwait(false);
                int count = (int)number;
                settings = key switch
                {
                    "--power" => settings with { RfPowerLevel = count },
                    "--wpm" => settings with { WordsPerMinute = count },
                    "--seconds" => settings with { SessionDurationSeconds = count },
                    "--calls" => settings with { MaximumCqCalls = count },
                    "--quiet-seconds" => settings with { ListenBeforeTransmitSeconds = count },
                    "--reply-seconds" => settings with { ReplyWaitSeconds = count },
                    "--cycle-seconds" => settings with { ListenBetweenCqCyclesSeconds = count },
                    "--max-tx" => settings with { MaximumTotalTransmissions = count },
                    "--messages" when ai => settings with { MaximumAiMessages = count },
                    _ => throw new ArgumentException("Неизвестный параметр режима робота.")
                };
            }
        }
        if (!confirmed) return await UsageAsync(output).ConfigureAwait(false);
        if (settings.FrequencyHz <= 0)
            throw new InvalidOperationException("Сначала сохраните частоту и параметры сессии в панели оператора.");
        OperatorLeaseResponse lease = await agent.AcquireLeaseAsync(new("CWCopilot без окна", 300), cancellationToken).ConfigureAwait(false);
        bool startRequested = false;
        bool started = false;
        try
        {
            startRequested = true;
            await sessions.StartStationSessionAsync(lease.LeaseToken,
                new(before.Revision, ai ? AgentRunMode.AiRobot : AgentRunMode.QsoRobot, settings, true), cancellationToken).ConfigureAwait(false);
            started = true;
            await output.WriteLineAsync("Робот работает на сервере станции. Настройки и ход сессии доступны в панели оператора. Ctrl+C — безопасная пауза после текущей передачи.")
                .ConfigureAwait(false);
            return await WaitAsync(sessions, output, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested && startRequested)
        {
            using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(90));
            await sessions.PauseStationSessionAsync(new(), cleanup.Token).ConfigureAwait(false);
            await WaitAsync(sessions, output, cleanup.Token).ConfigureAwait(false);
            return 130;
        }
        catch (Exception startFailure) when (startRequested && !started &&
            (startFailure is HttpRequestException { StatusCode: null } or OperationCanceledException))
        {
            // Ответ мог потеряться уже после запуска. Запуск не повторяем: сначала просим безопасную паузу.
            bool paused = false;
            for (int attempt = 0; attempt < 2 && !paused; attempt++)
            {
                using CancellationTokenSource reconcile = new(TimeSpan.FromSeconds(5));
                try
                {
                    await sessions.PauseStationSessionAsync(new(), reconcile.Token).ConfigureAwait(false);
                    paused = true;
                }
                catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException) { }
            }
            await output.WriteLineAsync(paused
                ? "Ответ на запуск потерян. Сервер получил запрос безопасной паузы; проверьте завершение текущей передачи в панели станции."
                : "Не удалось подтвердить запуск или паузу. Автомат мог запуститься на сервере. Восстановите соединение и проверьте сессию; команда запуска не повторялась.")
                .ConfigureAwait(false);
            return 4;
        }
        finally
        {
            if (!started)
            {
                using CancellationTokenSource cleanup = new(TimeSpan.FromSeconds(5));
                try { await agent.ReleaseLeaseAsync(lease.LeaseToken, cleanup.Token).ConfigureAwait(false); }
                catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException) { }
            }
        }
    }

    private static async Task<int> WaitAsync(IAgentStationSessionClient sessions, TextWriter output, CancellationToken token)
    {
        string? stage = null;
        while (true)
        {
            StationSessionSnapshot current = await sessions.GetStationSessionAsync(token).ConfigureAwait(false);
            if (current.Stage != stage) { await WriteStateAsync(output, current).ConfigureAwait(false); stage = current.Stage; }
            if (current.RunState is not (StationSessionRunState.Starting or StationSessionRunState.Running or StationSessionRunState.Pausing))
                return current.RunState == StationSessionRunState.Faulted || current.ErrorCode is not null ? 8 : 0;
            await Task.Delay(250, token).ConfigureAwait(false);
        }
    }

    private static Task WriteStateAsync(TextWriter output, StationSessionSnapshot value) => output.WriteLineAsync(
        $"Сессия: {value.Mode}; {value.RunState}; шаг {value.Stage}; передачи {value.AutomaticTransmitAttempts}; " +
        $"AI-запросы {value.AiRequestsUsed}; " + (value.Decisions is { Count: > 0 } decisions
            ? decisions[^1].Explanation : value.ErrorCode ?? ""));

    private static async Task<int> UsageAsync(TextWriter output)
    {
        await output.WriteLineAsync("Сохраните параметры в панели оператора; запуск без окна: agent session start <qso|ai> --confirm-tx. " +
            "Состояние: agent session status. Пауза: agent session pause. Команды agent robot qso/cq/ai также используют серверную сессию.")
            .ConfigureAwait(false);
        return 2;
    }
}
