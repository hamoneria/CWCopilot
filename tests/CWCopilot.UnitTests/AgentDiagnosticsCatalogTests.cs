using CWCopilot.Agent;
using CWCopilot.Contracts;

namespace CWCopilot.UnitTests;

public sealed class AgentDiagnosticsCatalogTests
{
    [Fact]
    public void ReturnsOnlySafeFileMetadataWithoutDirectoryPath()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-diagnostics-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllText(Path.Combine(directory, "cwcopilot-agent-synthetic.log"), "test");
            File.WriteAllText(Path.Combine(directory, "private.wav"), "not listed");
            AgentDiagnosticsCatalog catalog = new(directory);

            AgentDiagnosticFile file = Assert.Single(catalog.GetRecent(20).Files);

            Assert.Equal("cwcopilot-agent-synthetic.log", file.Name);
            Assert.DoesNotContain(directory, file.Name, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
