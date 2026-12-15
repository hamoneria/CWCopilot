using CWCopilot.Agent;
using Microsoft.Extensions.Logging;

namespace CWCopilot.UnitTests;

public sealed class AgentFileLoggerProviderTests
{
    [Fact]
    public async Task WritesSingleLineUtf8DiagnosticWithoutStackTrace()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-agent-log-tests",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "agent.log");
        try
        {
            using (AgentFileLoggerProvider provider = new(path))
            {
                ILogger logger = provider.CreateLogger("Synthetic.Category");
                logger.Log(
                    LogLevel.Error,
                    new EventId(7),
                    "metadata\nonly",
                    new InvalidOperationException("synthetic\nfailure"),
                    static (state, _) => state);
            }

            string[] lines = await File.ReadAllLinesAsync(path);
            string line = Assert.Single(lines);
            Assert.Contains("Error Synthetic.Category", line, StringComparison.Ordinal);
            Assert.Contains("metadata only", line, StringComparison.Ordinal);
            Assert.Contains("InvalidOperationException: synthetic failure", line, StringComparison.Ordinal);
            Assert.DoesNotContain(" at ", line, StringComparison.Ordinal);
            Assert.DoesNotContain(Environment.UserName, line, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RemovesLocalRootsAndUserNameFromDiagnosticMessage()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-agent-log-tests",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "agent.log");
        try
        {
            using (AgentFileLoggerProvider provider = new(path))
            {
                ILogger logger = provider.CreateLogger("Synthetic.Category");
                string message =
                    $"Content root path: {AppContext.BaseDirectory}; user {Environment.UserName}";
                logger.Log(
                    LogLevel.Information,
                    new EventId(8),
                    message,
                    exception: null,
                    static (state, _) => state);
            }

            string text = await File.ReadAllTextAsync(path);
            Assert.Contains("<local>", text, StringComparison.Ordinal);
            Assert.Contains("<user>", text, StringComparison.Ordinal);
            Assert.DoesNotContain(AppContext.BaseDirectory, text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Environment.UserName, text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
