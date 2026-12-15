using System.Globalization;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.Cli;

public static class QsoRobotTransmitTestCommand
{
    public static async Task<int> RunAsync(
        IAgentApiClient agent,
        IReadOnlyList<string> args,
        int argumentCount,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        long? frequencyHz = null;
        string? text = null;
        string? confirmation = null;
        int wordsPerMinute = 20;
        int power = AgentProtocol.DefaultRfPowerLevel;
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
            else if (name.Equals("--text", StringComparison.OrdinalIgnoreCase))
            {
                text = value;
            }
            else if (name.Equals("--wpm", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedWpm))
            {
                wordsPerMinute = parsedWpm;
            }
            else if (name.Equals("--power", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedPower))
            {
                power = parsedPower;
            }
            else if (name.Equals("--confirm", StringComparison.OrdinalIgnoreCase))
            {
                confirmation = value;
            }
            else
            {
                return await WriteUsageAsync(output).ConfigureAwait(false);
            }
        }

        if (frequencyHz is null ||
            string.IsNullOrWhiteSpace(text) ||
            wordsPerMinute is < AgentProtocol.MinimumCwWordsPerMinute or
                > AgentProtocol.MaximumCwWordsPerMinute ||
            power is < 0 or > AgentProtocol.MaximumRfPowerLevel ||
            !string.Equals(
                confirmation,
                AgentProtocol.QsoRobotArmConfirmation,
                StringComparison.Ordinal))
        {
            return await WriteUsageAsync(output).ConfigureAwait(false);
        }

        string? leaseToken = null;
        try
        {
            AgentSettingsResponse settings = await agent.GetSettingsAsync(cancellationToken)
                .ConfigureAwait(false);
            if (settings.Operator is null)
            {
                throw new InvalidOperationException("The operator profile is not configured.");
            }

            OperatorLeaseResponse lease = await agent.AcquireLeaseAsync(
                    new AcquireOperatorLeaseRequest("CWCopilot QSO-robot TX test", 120),
                    cancellationToken)
                .ConfigureAwait(false);
            leaseToken = lease.LeaseToken;
            AgentStatusResponse connected = await agent.ConnectRadioAsync(
                    leaseToken,
                    cancellationToken)
                .ConfigureAwait(false);
            EnsureConnected(connected);
            AgentStatusResponse configured = await agent.ConfigureReceiveAsync(
                    leaseToken,
                    new ConfigureReceiveRequest(
                        frequencyHz.Value,
                        AgentRadioMode.Cw,
                        Filter: 1,
                        SquelchLevel: 0),
                    cancellationToken)
                .ConfigureAwait(false);
            EnsureConnected(configured);
            AgentStatusResponse monitoring = await agent.StartAudioMonitorAsync(
                    leaseToken,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!monitoring.Audio.IsMonitoring)
            {
                throw new InvalidOperationException("USB audio receive is not running.");
            }

            QsoRobotArmStatus arm = await agent.ArmQsoRobotAsync(
                    leaseToken,
                    new QsoRobotArmRequest(
                        AgentProtocol.QsoRobotArmConfirmation,
                        frequencyHz.Value,
                        power,
                        wordsPerMinute,
                        DurationSeconds: 90,
                        MaximumMessages: 1),
                    cancellationToken)
                .ConfigureAwait(false);
            if (!arm.IsArmed)
            {
                throw new InvalidOperationException(
                    "The Agent did not confirm the QSO robot TX test arm.");
            }

            await output.WriteLineAsync(
                    "QSO robot TX test armed: one message, at most 90 seconds, STOP without a lease.")
                .ConfigureAwait(false);
            SendCwResponse response = await agent.SendQsoRobotCwAsync(
                    leaseToken,
                    new SendCwRequest(
                        text.Trim().ToUpperInvariant(),
                        wordsPerMinute,
                        frequencyHz.Value,
                        power,
                        AgentProtocol.QsoRobotCwConfirmation),
                    cancellationToken)
                .ConfigureAwait(false);
            AgentStatusResponse resumed = await agent.StartAudioMonitorAsync(
                    leaseToken,
                    cancellationToken)
                .ConfigureAwait(false);
            bool success = response.Accepted &&
                response.RadioStateRestored &&
                resumed.Audio.IsMonitoring;
            await output.WriteLineAsync(
                    $"QSO-robot TX test: accepted {response.Accepted}; " +
                    $"characters {response.CharacterCount}; restore {response.RadioStateRestored}; " +
                    $"audio resumed {resumed.Audio.IsMonitoring}. Transmitted text is not printed.")
                .ConfigureAwait(false);
            return success ? 0 : 7;
        }
        finally
        {
            if (leaseToken is not null)
            {
                try
                {
                    await agent.StopAsync(CancellationToken.None).ConfigureAwait(false);
                }
                finally
                {
                    try
                    {
                        await agent.ReleaseLeaseAsync(leaseToken, CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                    catch (HttpRequestException)
                    {
                        // STOP has already disarmed QSO robot and restored the radio.
                    }
                }
            }
        }
    }

    private static void EnsureConnected(AgentStatusResponse status)
    {
        if (status.Radio.ConnectionState != AgentDeviceConnectionState.Connected)
        {
            throw new InvalidOperationException(
                status.Radio.LastError ?? "The radio is not connected.");
        }
    }

    private static async Task<int> WriteUsageAsync(TextWriter output)
    {
        await output.WriteLineAsync(
                "Error: agent robot send-test --frequency-hz <Hz> --text <message> " +
                "--confirm QSO_ROBOT_TX_ARM [--power 0-255] [--wpm 6-48].")
            .ConfigureAwait(false);
        return 2;
    }
}
