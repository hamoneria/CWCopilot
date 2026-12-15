namespace CWCopilot.Web;

internal static partial class WebLog
{
    [LoggerMessage(1001, LogLevel.Information, "Web operator lease acquired.")]
    public static partial void LeaseAcquired(ILogger logger);

    [LoggerMessage(1002, LogLevel.Information, "Web operator lease released.")]
    public static partial void LeaseReleased(ILogger logger);

    [LoggerMessage(1003, LogLevel.Information, "Web operator handoff requested.")]
    public static partial void HandoffRequested(ILogger logger);

    [LoggerMessage(1004, LogLevel.Information,
        "Web RX started at {FrequencyHz} Hz in {Mode} mode.")]
    public static partial void ReceiveStarted(
        ILogger logger,
        long frequencyHz,
        CWCopilot.Contracts.AgentRadioMode mode);

    [LoggerMessage(1005, LogLevel.Information,
        "Web RX stopped through independent Agent STOP.")]
    public static partial void ReceiveStopped(ILogger logger);

    [LoggerMessage(1006, LogLevel.Information, "Web operator handoff claimed.")]
    public static partial void HandoffClaimed(ILogger logger);

    [LoggerMessage(1007, LogLevel.Information,
        "Web operator handoff {Resolution}.")]
    public static partial void HandoffResolved(ILogger logger, string resolution);

    [LoggerMessage(1008, LogLevel.Information,
        "Web manual CW transmission completed: {CharacterCount} characters; text omitted.")]
    public static partial void TransmitCompleted(ILogger logger, int characterCount);

    [LoggerMessage(1009, LogLevel.Information,
        "Completed Web QSO appended to the private ADIF log; callsign omitted.")]
    public static partial void QsoLogged(ILogger logger);
}
