using CWCopilot.Application.Qso;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.AI;

public sealed class AiRobotConversationCoordinator
{
    private readonly StandardQsoAssistant _formalQsoAssistant;
    private readonly AiRobotSession _chatSession;

    public AiRobotConversationCoordinator(
        OperatorProfile operatorProfile,
        AiRobotSession chatSession)
    {
        ArgumentNullException.ThrowIfNull(operatorProfile);
        ArgumentNullException.ThrowIfNull(chatSession);
        _formalQsoAssistant = new StandardQsoAssistant(operatorProfile);
        _chatSession = chatSession;
    }

    public QsoSuggestion? ProcessFormalReceived(string receivedText) =>
        _formalQsoAssistant.ProcessReceived(receivedText);

    public void ConfirmFormalSent(QsoSuggestion suggestion, string transmittedText) =>
        _formalQsoAssistant.ConfirmSent(suggestion, transmittedText);

    public Task<AiRobotStepResult> ProcessChatReceivedAsync(
        string receivedText,
        int wordsPerMinute,
        CancellationToken cancellationToken = default) =>
        _chatSession.ProcessReceivedAsync(receivedText, wordsPerMinute, cancellationToken);
}
