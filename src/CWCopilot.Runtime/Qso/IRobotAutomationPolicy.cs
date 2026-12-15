namespace CWCopilot.Runtime.Qso;

/// <summary>Дополнительные ограничения серверной сессии, проверяемые до выбора и передачи.</summary>
public interface IRobotAutomationPolicy
{
    Task<string?> SelectReceivedTurnAsync(string text, long frequencyHz, CancellationToken cancellationToken);
    bool AllowsCorrespondent(string callsign);
    Task BeforeTransmitAsync(TimeSpan duration, CancellationToken cancellationToken);
}
