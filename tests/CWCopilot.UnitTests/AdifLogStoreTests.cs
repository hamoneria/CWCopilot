using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Storage.Adif;

namespace CWCopilot.UnitTests;

public sealed class AdifLogStoreTests
{
    [Fact]
    public async Task ConcurrentStoreInstancesPreserveEveryAcknowledgedRecord()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "synthetic.adi");
        try
        {
            DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            await Task.WhenAll(Enumerable.Range(0, 60).Select(async index =>
            {
                using AdifLogStore store = new(path, TimeProvider.System);
                await store.AppendAsync(new(start.AddSeconds(index), "XX1TEST", new(14_060_000)), "XX0TEST");
            }));
            IReadOnlyList<AdifLogRecord> records = await new AdifLogReader(path).ReadAsync();
            Assert.Equal(60, records.Count);
            Assert.Equal(60, records.Select(record => record.StartedAtUtc).Distinct().Count());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task RetriedAppendDoesNotDuplicateConfirmedContact()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "synthetic.adi");
        try
        {
            using (AdifLogStore first = new(path, TimeProvider.System))
                await first.AppendAsync(CreateEntry("XX1TEST"), "XX0TEST");
            using (AdifLogStore retry = new(path, TimeProvider.System))
                await retry.AppendAsync(CreateEntry("XX1TEST"), "XX0TEST");
            Assert.Single(await new AdifLogReader(path).ReadAsync());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task AppendCreatesHeaderAndKeepsAllRecords()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"cwcopilot-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "synthetic.adi");
        try
        {
            FakeTimeProvider timeProvider = new(
                new DateTimeOffset(2026, 2, 3, 11, 5, 6, TimeSpan.Zero));
            using AdifLogStore store = new(path, timeProvider, "0.1.0-test");

            await store.AppendAsync(CreateEntry("XX1TEST"), "XX0TEST");
            await store.AppendAsync(CreateEntry("XX2TEST"), "XX0TEST");

            string contents = await File.ReadAllTextAsync(path);
            Assert.Contains("<ADIF_VER:5>3.1.7", contents, StringComparison.Ordinal);
            Assert.Equal(2, CountOccurrences(contents, "<EOR>"));
            Assert.Contains("<CALL:7>XX1TEST", contents, StringComparison.Ordinal);
            Assert.Contains("<CALL:7>XX2TEST", contents, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private static QsoLogEntry CreateEntry(string callsign) => new(
        new DateTimeOffset(2026, 2, 3, 11, 5, 6, TimeSpan.Zero),
        callsign,
        new RadioFrequency(7_030_000));

    private static int CountOccurrences(string value, string fragment) =>
        value.Split(fragment, StringSplitOptions.None).Length - 1;

    private sealed class FakeTimeProvider(DateTimeOffset value) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => value;
    }
}
