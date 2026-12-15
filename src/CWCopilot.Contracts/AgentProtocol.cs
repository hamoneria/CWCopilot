namespace CWCopilot.Contracts;

public static class AgentProtocol
{
    public const string AccessTokenHeaderName = "X-CWCopilot-Access-Token";
    public const string ClientInstanceHeaderName = "X-CWCopilot-Client-Instance";
    public const string HandoffClaimHeaderName = "X-CWCopilot-Handoff-Claim";
    public const string ManualCwConfirmation = "CW_SEND_AUTHORIZED";
    public const string ReceiveNotReadyErrorCode = "receive_not_ready";

    public const string QsoRobotArmConfirmation = "QSO_ROBOT_TX_ARM";

    public const string QsoRobotCwConfirmation = "QSO_ROBOT_TX_AUTHORIZED";

    public const int MaximumConfirmedCwCharacters = 120;

    public const int MaximumConfirmedCwDurationSeconds = 45;

    public const int MaximumQsoRobotArmDurationSeconds = 300;

    public const int MaximumQsoRobotSessionDurationSeconds = 28_800;

    public const int MaximumStandardQsoRobotMessagesPerArm = 3;

    public const int MaximumCqRobotMessagesPerArm = 5;

    public const int MaximumQsoRobotMessagesPerArm = MaximumCqRobotMessagesPerArm;

    public const int MaximumAutomaticTransmissionsPerSession = 60;
    public const int MaximumCqRobotTransmissionsPerSession = MaximumAutomaticTransmissionsPerSession;

    public const int DefaultRfPowerLevel = 13;
    public const int MaximumRfPowerLevel = 255;
    public const int MinimumCwWordsPerMinute = 6;
    public const int MaximumCwWordsPerMinute = 48;
    public const string Version = "1.0";

    public const string LeaseHeaderName = "X-CWCopilot-Operator-Lease";
}
