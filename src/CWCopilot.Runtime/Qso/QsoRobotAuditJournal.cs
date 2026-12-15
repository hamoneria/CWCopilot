using System.Text;
using System.Text.Json;

namespace CWCopilot.Runtime.Qso;

public sealed class QsoRobotAuditJournal : IQsoRobotAgentAuditSink, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly StreamWriter _writer;
    private bool _hasTerminalRecord;
    private bool _disposed;
    private int _messageCount;

    private QsoRobotAuditJournal(string path, StreamWriter writer)
    {
        Path = path;
        _writer = writer;
    }

    public string Path { get; }

    public static async Task<QsoRobotAuditJournal> CreateAsync(
        string directory,
        DateTimeOffset startedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(
            directory,
            $"cwcopilot-qso-robot-audit-{startedAtUtc:yyyyMMddTHHmmssfffZ}-" +
            $"{Guid.NewGuid():N}.jsonl");
        FileStream stream = new(
            path,
            FileMode.Create,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);
        StreamWriter writer = new(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        QsoRobotAuditJournal journal = new(path, writer);
        try
        {
            await journal.WriteAndFlushAsync(
                    new
                    {
                        Type = "session_started",
                        StartedAtUtc = startedAtUtc
                    },
                    cancellationToken)
                .ConfigureAwait(false);
            return journal;
        }
        catch
        {
            await writer.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask AppendEventAsync(
        QsoRobotAgentAuditEvent auditEvent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        ThrowIfCompleted();
        await WriteAndFlushAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        _messageCount++;
    }

    public async Task AppendResultAsync(
        QsoRobotAgentRunResult result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ThrowIfCompleted();
        await WriteTerminalAsync(
                result.Completed,
                result.Outcome,
                result.FinalPhase.ToString(),
                result.Audit.Count,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (!_hasTerminalRecord)
            {
                await WriteTerminalAsync(
                        completed: false,
                        outcome: "interrupted",
                        finalPhase: null,
                        _messageCount,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _disposed = true;
            await _writer.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task WriteTerminalAsync(
        bool completed,
        string outcome,
        string? finalPhase,
        int messageCount,
        CancellationToken cancellationToken)
    {
        await WriteAndFlushAsync(
                new
                {
                    Type = "result",
                    Completed = completed,
                    Outcome = outcome,
                    FinalPhase = finalPhase,
                    MessageCount = messageCount
                },
                cancellationToken)
            .ConfigureAwait(false);
        _hasTerminalRecord = true;
    }

    private async Task WriteAndFlushAsync(object value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await _writer.WriteLineAsync(JsonSerializer.Serialize(value, JsonOptions))
            .ConfigureAwait(false);
        await _writer.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private void ThrowIfCompleted()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_hasTerminalRecord)
        {
            throw new InvalidOperationException("The QSO robot audit is already complete.");
        }
    }
}
