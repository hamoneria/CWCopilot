using CWCopilot.Agent;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class OperatorTakeoverPolicyTests
{
    [Theory]
    [InlineData(AgentActivity.Idle)]
    [InlineData(AgentActivity.Receiving)]
    public void AllowsTakeoverOnlyWhenRadioConfirmsRx(AgentActivity activity)
    {
        AgentStatusResponse status = CreateStatus(activity, isTransmitting: false);

        Assert.True(OperatorTakeoverPolicy.IsSafe(status));
    }

    [Fact]
    public void RejectsTakeoverWhenRadioReportsTx()
    {
        AgentStatusResponse status = CreateStatus(AgentActivity.Idle, isTransmitting: true);

        Assert.False(OperatorTakeoverPolicy.IsSafe(status));
    }

    [Fact]
    public void RejectsTakeoverWhenActivityStillReportsTx()
    {
        AgentStatusResponse status = CreateStatus(AgentActivity.Transmitting, isTransmitting: false);

        Assert.False(OperatorTakeoverPolicy.IsSafe(status));
    }

    private static AgentStatusResponse CreateStatus(
        AgentActivity activity,
        bool isTransmitting) =>
        new(
            AgentProtocol.Version,
            Revision: 1,
            DateTimeOffset.UnixEpoch,
            AgentRunMode.Manual,
            activity,
            new AgentRadioStatus(
                "Synthetic Radio",
                AgentDeviceConnectionState.Connected,
                FrequencyHz: 14_050_000,
                Mode: "CW",
                isTransmitting,
                TransmitInterlockEnabled: true,
                LastError: null),
            new AgentAudioStatus(
                AgentDeviceConnectionState.Connected,
                "Synthetic Audio",
                IsMonitoring: true,
                LastError: null),
            OperatorLease: null);
}
