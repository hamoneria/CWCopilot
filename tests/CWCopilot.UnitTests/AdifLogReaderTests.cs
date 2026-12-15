using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Storage.Adif;

namespace CWCopilot.UnitTests;

public sealed class AdifLogReaderTests
{
    [Fact]
    public async Task ReadsSyntheticRecordsWrittenByLogStore()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-adif-reader-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "synthetic.adi");
        try
        {
            using AdifLogStore writer = new(path, TimeProvider.System);
            await writer.AppendAsync(
                new QsoLogEntry(
                    new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
                    "XX1TEST",
                    new RadioFrequency(14_060_000),
                    "599",
                    "579"),
                "XX0TEST");

            AdifLogReader reader = new(path);
            AdifLogRecord record = Assert.Single(await reader.ReadAsync());

            Assert.Equal("XX1TEST", record.Callsign);
            Assert.Equal(14.06m, record.FrequencyMegahertz);
            Assert.Equal("CW", record.Mode);
            Assert.Equal("599", record.RstSent);
            Assert.Equal("579", record.RstReceived);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task MissingLogReturnsEmptyList()
    {
        string path = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-missing-{Guid.NewGuid():N}.adi");

        AdifLogReader reader = new(path);

        Assert.Empty(await reader.ReadAsync());
    }
}
