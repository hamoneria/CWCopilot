using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class CWCopilotDataPathsTests
{
    [Fact]
    public void UsesPrivateLocalDirectoryWithoutInstalledMarker()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            CWCopilotDataPaths paths = CWCopilotDataPaths.Resolve(
                root,
                Path.Combine(root, "program-data"),
                Path.Combine(root, "user-data"));

            Assert.True(paths.IsPortable);
            Assert.Equal(Path.Combine(root, "local"), paths.MachineRoot);
            Assert.Equal(paths.MachineRoot, paths.UserRoot);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SeparatesMachineAndUserDataForInstalledProduct()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(root, CWCopilotDataPaths.InstalledMarkerFileName),
                string.Empty);
            string common = Path.Combine(root, "program-data");
            string user = Path.Combine(root, "user-data");

            CWCopilotDataPaths paths = CWCopilotDataPaths.Resolve(root, common, user);

            Assert.False(paths.IsPortable);
            Assert.Equal(Path.Combine(common, "CWCopilot", "Agent"), paths.MachineRoot);
            Assert.Equal(Path.Combine(user, "CWCopilot", "Desktop"), paths.UserRoot);
            Assert.NotEqual(paths.MachineSettingsDirectory, paths.UserSettingsDirectory);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DetectsInstalledMarkerForNestedComponent()
    {
        string root = CreateTemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(root, CWCopilotDataPaths.InstalledMarkerFileName),
                string.Empty);
            string component = Path.Combine(root, "components");
            Directory.CreateDirectory(component);

            CWCopilotDataPaths paths = CWCopilotDataPaths.Resolve(
                component,
                Path.Combine(root, "program-data"),
                Path.Combine(root, "user-data"));

            Assert.False(paths.IsPortable);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CreateTemporaryDirectory()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-data-paths",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
