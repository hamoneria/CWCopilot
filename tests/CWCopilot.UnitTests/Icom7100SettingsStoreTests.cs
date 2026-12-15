using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

public sealed class Icom7100SettingsStoreTests
{
    [Fact]
    public async Task RoundTripPreservesPrivateHardwareSettings()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-settings-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "ic7100.json");
        try
        {
            Icom7100Settings expected = new(
                "COM999",
                19_200,
                1,
                "synthetic-wasapi-id",
                "Synthetic USB Audio CODEC",
                "XX0TEST",
                145_500_000,
                "Fm",
                14_060_000,
                ["2 m", "12 m"],
                new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
                {
                    ["2 m"] = 128,
                    ["12 m"] = 64
                });
            Icom7100SettingsStore store = new(path);

            await store.SaveAsync(expected);
            Icom7100Settings? actual = await store.LoadAsync();

            Assert.NotNull(actual);
            Assert.Equal(
                expected with
                {
                    AllowedTransmitBands = null,
                    MaximumRfPowerLevelsByBand = null
                },
                actual with
                {
                    AllowedTransmitBands = null,
                    MaximumRfPowerLevelsByBand = null
                });
            Assert.Equal(["12 m", "2 m"], Assert.IsType<string[]>(actual.AllowedTransmitBands));
            Assert.Equal(64, actual.MaximumRfPowerLevelsByBand?["12 m"]);
            Assert.Equal(128, actual.MaximumRfPowerLevelsByBand?["2 m"]);
            Assert.True(File.Exists(path));
            Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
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
