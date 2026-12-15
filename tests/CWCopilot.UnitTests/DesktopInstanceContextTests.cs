using CWCopilot.Desktop;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class DesktopInstanceContextTests
{
    [Theory]
    [InlineData("--instance", "station-a")]
    [InlineData("--profile", "station_b")]
    public void NamedInstanceUsesAnIsolatedUserDataRoot(
        string option,
        string name)
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-instance-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            DesktopInstanceContext.Configure([option, name]);

            var paths = DesktopInstanceContext.ResolveDataPaths(directory);

            Assert.Equal(name, DesktopInstanceContext.InstanceName);
            Assert.EndsWith(
                Path.Combine("local", "instances", name),
                paths.UserRoot,
                StringComparison.OrdinalIgnoreCase);
            Assert.Contains(
                $"/Instances/{name}/",
                DesktopInstanceContext.CredentialPrefix("Remote")
                    .Replace('\\', '/'),
                StringComparison.Ordinal);
            Assert.Contains(
                $"--instance {name}",
                DesktopInstanceContext.RestartArguments,
                StringComparison.Ordinal);
            Assert.Equal(
                $"CWCopilot · {name}",
                DesktopInstanceContext.BuildWindowTitle());
        }
        finally
        {
            DesktopInstanceContext.Configure([]);
        }
    }

    [Fact]
    public void DifferentInstancesCannotShareSettingsOrDiagnostics()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-instance-tests",
            Guid.NewGuid().ToString("N"));
        try
        {
            DesktopInstanceContext.Configure(["--instance", "station-a"]);
            var first = DesktopInstanceContext.ResolveDataPaths(directory);
            string firstTitle = DesktopInstanceContext.BuildWindowTitle();
            DesktopInstanceContext.Configure(["--instance", "station-b"]);
            var second = DesktopInstanceContext.ResolveDataPaths(directory);
            string secondTitle = DesktopInstanceContext.BuildWindowTitle();

            Assert.NotEqual(first.UserSettingsDirectory, second.UserSettingsDirectory);
            Assert.NotEqual(first.UserDiagnosticsDirectory, second.UserDiagnosticsDirectory);
            Assert.NotEqual(first.UserSimulationsDirectory, second.UserSimulationsDirectory);
            Assert.NotEqual(firstTitle, secondTitle);
            Assert.Contains("station-a", firstTitle, StringComparison.Ordinal);
            Assert.Contains("station-b", secondTitle, StringComparison.Ordinal);
        }
        finally
        {
            DesktopInstanceContext.Configure([]);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("station a")]
    [InlineData("../station")]
    [InlineData("станция")]
    public void RejectsUnsafeExplicitInstanceNames(string name)
    {
        try
        {
            Assert.Throws<InvalidOperationException>(
                () => DesktopInstanceContext.Configure(["--instance", name]));
        }
        finally
        {
            DesktopInstanceContext.Configure([]);
        }
    }

    [Fact]
    public void DefaultInstanceKeepsLegacyDataLocation()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-instance-tests",
            Guid.NewGuid().ToString("N"));
        DesktopInstanceContext.Configure([]);

        var paths = DesktopInstanceContext.ResolveDataPaths(directory);

        Assert.Equal(
            Path.Combine(Path.GetFullPath(directory), "local"),
            paths.UserRoot);
        Assert.Equal(string.Empty, DesktopInstanceContext.RestartArguments);
    }
}
