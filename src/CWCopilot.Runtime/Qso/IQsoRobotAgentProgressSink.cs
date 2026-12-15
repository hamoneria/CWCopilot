namespace CWCopilot.Runtime.Qso;

public interface IQsoRobotAgentProgressSink
{
    ValueTask ReportAsync(
        QsoRobotAgentProgress progress,
        CancellationToken cancellationToken = default);
}
