namespace CWCopilot.Domain.Qso;

public enum QsoPhase
{
    Listening,
    AwaitingCqTransmissionConfirmation,
    AwaitingCallAnswer,
    AwaitingCallReplyConfirmation,
    AwaitingExchange,
    AwaitingExchangeConfirmation,
    AwaitingClosing,
    AwaitingClosingConfirmation,
    Completed
}
