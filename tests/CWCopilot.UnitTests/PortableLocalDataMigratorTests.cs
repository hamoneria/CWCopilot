using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class PortableLocalDataMigratorTests
{
    [Fact]
    public void CopiesOnlyMissingSettingsAndLogbookFromSiblingLegacyProduct()
    {
        string root = Path.Combine(
            Path.GetTempPath(),
            "cwcopilot-portable-migration",
            Guid.NewGuid().ToString("N"));
        string legacy = Path.Combine(root, "CWCopilot-Desktop-win-x64");
        string product = Path.Combine(root, "CWCopilot-Product-win-x64");
        try
        {
            Directory.CreateDirectory(Path.Combine(legacy, "local", "settings"));
            Directory.CreateDirectory(Path.Combine(legacy, "local", "logbook"));
            Directory.CreateDirectory(Path.Combine(legacy, "local", "diagnostics"));
            File.WriteAllText(
                Path.Combine(legacy, "local", "settings", "ic7100.json"),
                "{\"PortName\":\"COM999\"}");
            File.WriteAllText(
                Path.Combine(legacy, "local", "logbook", "cwcopilot.adi"),
                "<CALL:7>XX1TEST");
            File.WriteAllText(
                Path.Combine(legacy, "local", "diagnostics", "private.log"),
                "synthetic diagnostics");
            Directory.CreateDirectory(Path.Combine(product, "local", "settings"));
            File.WriteAllText(
                Path.Combine(product, "local", "settings", "operator.json"),
                "{\"Callsign\":\"XX0TEST\"}");

            int copied = PortableLocalDataMigrator.TryMigrate(
                product + Path.DirectorySeparatorChar);

            Assert.Equal(2, copied);
            Assert.True(File.Exists(
                Path.Combine(product, "local", "settings", "ic7100.json")));
            Assert.True(File.Exists(
                Path.Combine(product, "local", "settings", "operator.json")));
            Assert.True(File.Exists(
                Path.Combine(product, "local", "logbook", "cwcopilot.adi")));
            Assert.False(Directory.Exists(
                Path.Combine(product, "local", "diagnostics")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
