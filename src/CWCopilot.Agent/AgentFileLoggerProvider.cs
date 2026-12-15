using System.Globalization;
using System.Text;

namespace CWCopilot.Agent;

internal sealed class AgentFileLoggerProvider : ILoggerProvider
{
    private readonly object _sync = new();
    private readonly StreamWriter _writer;
    private bool _disposed;

    public AgentFileLoggerProvider(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string? directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _writer = new StreamWriter(
            path,
            append: false,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
        {
            AutoFlush = true
        };
    }

    public ILogger CreateLogger(string categoryName) =>
        new AgentFileLogger(this, categoryName);

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _writer.Dispose();
        }
    }

    private void Write(
        LogLevel level,
        string category,
        EventId eventId,
        string message,
        Exception? exception)
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                string safeMessage = Sanitize(message);
                _writer.Write(
                    $"{DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture)} " +
                    $"{level} {category} [{eventId.Id}] {safeMessage}");
                if (exception is not null)
                {
                    _writer.Write(
                        $" | {exception.GetType().Name}: " +
                        Sanitize(exception.Message));
                }

                _writer.WriteLine();
            }
            catch (IOException)
            {
                // Losing a diagnostic file must not interfere with STOP or restore.
            }
            catch (ObjectDisposedException)
            {
                // The host is already shutting down the provider.
            }
        }
    }

    private static string Sanitize(string value)
    {
        string sanitized = value.ReplaceLineEndings(" ");
        string[] privateRoots =
        [
            AppContext.BaseDirectory,
            Environment.CurrentDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Path.GetTempPath()
        ];
        foreach (string root in privateRoots
                     .Where(static root => !string.IsNullOrWhiteSpace(root))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(static root => root.Length))
        {
            sanitized = sanitized.Replace(
                root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                "<local>",
                StringComparison.OrdinalIgnoreCase);
        }

        string userName = Environment.UserName;
        if (!string.IsNullOrWhiteSpace(userName))
        {
            sanitized = sanitized.Replace(
                userName,
                "<user>",
                StringComparison.OrdinalIgnoreCase);
        }

        return sanitized;
    }

    private sealed class AgentFileLogger(
        AgentFileLoggerProvider provider,
        string categoryName) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (IsEnabled(logLevel))
            {
                provider.Write(
                    logLevel,
                    categoryName,
                    eventId,
                    formatter(state, exception),
                    exception);
            }
        }
    }
}
