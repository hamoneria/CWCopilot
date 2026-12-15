using CWCopilot.Domain.Qso;
using CWCopilot.Storage.Adif;

namespace CWCopilot.UnitTests;

public sealed class AdifLogbookManagerTests
{
    [Fact]
    public async Task ImportEditExportPreservesUnknownFieldsAndLiteralTags()
    {
        using TestLog log = new();
        string content = "<APP_SOURCE:9>synthetic<EOH>" + Record("XX1TEST") + "<COMMENT:12>hello <EOR>!<APP_TEST:5>value<EOR>";
        AdifLogbookChange imported = await log.Manager.ImportAsync(content);
        Assert.Equal(1, imported.Changed);
        AdifDocumentRecord original = Assert.Single((await log.Manager.ReadAsync()).Records);
        Assert.Equal("hello <EOR>!", original.Get("COMMENT"));
        await log.Manager.UpdateAsync(original.Id, new Dictionary<string, string> { ["RST_RCVD"] = "579" });
        AdifDocumentRecord updated = Assert.Single((await log.Manager.ReadAsync()).Records);
        Assert.Equal("value", updated.Get("APP_TEST"));
        Assert.Equal("hello <EOR>!", updated.Get("COMMENT"));
        Assert.Equal("579", updated.Get("RST_RCVD"));
        Assert.Equal("synthetic", (await log.Manager.ReadAsync()).HeaderFields["APP_SOURCE"]);
        Assert.NotEqual(original.Id, updated.Id);
        Assert.Single(await new AdifLogReader(log.Path).ReadAsync());
        Assert.Equal(2, log.Manager.ListBackups().Count);
    }

    [Fact]
    public async Task InvalidImportIsAtomicAndDoesNotCreateBackupOrLoseExistingQso()
    {
        using TestLog log = new();
        await log.Manager.ImportAsync(Record("XX1TEST") + "<EOR>");
        string before = await File.ReadAllTextAsync(log.Path);
        int backups = log.Manager.ListBackups().Count;
        await Assert.ThrowsAsync<InvalidDataException>(() => log.Manager.ImportAsync(
            Record("XX2TEST") + "<EOR>" + Record("XX3TEST") + "<RST_RCVD:99>579<EOR>"));
        Assert.Equal(before, await File.ReadAllTextAsync(log.Path));
        Assert.Equal(backups, log.Manager.ListBackups().Count);
    }

    [Fact]
    public async Task ConcurrentEditConflictDoesNotOverwriteFirstOperatorChanges()
    {
        using TestLog log = new();
        await log.Manager.ImportAsync(Record("XX1TEST") + "<EOR>");
        string originalId = Assert.Single((await log.Manager.ReadAsync()).Records).Id;
        AdifLogbookManager other = new(log.Path, TimeProvider.System);
        await log.Manager.UpdateAsync(originalId, new Dictionary<string, string> { ["RST_RCVD"] = "579" });
        await Assert.ThrowsAsync<AdifLogbookConflictException>(() => other.UpdateAsync(originalId,
            new Dictionary<string, string> { ["RST_RCVD"] = "599" }));
        await Assert.ThrowsAsync<AdifLogbookConflictException>(() => other.DeleteAsync(originalId));
        Assert.Equal("579", Assert.Single((await other.ReadAsync()).Records).Get("RST_RCVD"));
    }

    [Fact]
    public async Task RestoreMakesUndoBackupAndRejectsPathTraversal()
    {
        using TestLog log = new();
        await log.Manager.ImportAsync(Record("XX1TEST") + "<EOR>");
        AdifLogbookBackup original = await log.Manager.BackupAsync();
        await log.Manager.ImportAsync(Record("XX2TEST") + "<EOR>");
        AdifLogbookChange restored = await log.Manager.RestoreAsync(original.Id);
        Assert.Single((await log.Manager.ReadAsync()).Records);
        Assert.NotNull(restored.BackupId);
        await log.Manager.RestoreAsync(restored.BackupId);
        Assert.Equal(2, (await log.Manager.ReadAsync()).Records.Count);
        await Assert.ThrowsAsync<ArgumentException>(() => log.Manager.RestoreAsync("../other"));
    }

    [Fact]
    public async Task ImportedCopiesAndRetriedAppendDoNotDuplicateEditedRecord()
    {
        using TestLog log = new();
        QsoLogEntry entry = new(new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero), "XX1TEST", new(14_060_000), "599", "599");
        using (AdifLogStore writer = new(log.Path, TimeProvider.System)) await writer.AppendAsync(entry, "XX0TEST");
        AdifDocumentRecord original = Assert.Single((await log.Manager.ReadAsync()).Records);
        await log.Manager.UpdateAsync(original.Id, new Dictionary<string, string> { ["RST_RCVD"] = "579" });
        // Внешний журнал может не содержать STATION_CALLSIGN; такая копия также распознаётся.
        AdifLogbookChange import = await log.Manager.ImportAsync(Record("XX1TEST") + "<RST_RCVD:3>599<EOR>");
        Assert.Equal(0, import.Changed);
        Assert.Equal(1, import.Skipped);
        using (AdifLogStore retry = new(log.Path, TimeProvider.System)) await retry.AppendAsync(entry, "XX0TEST");
        Assert.Equal("579", Assert.Single((await log.Manager.ReadAsync()).Records).Get("RST_RCVD"));
    }

    [Fact]
    public async Task AppendAndImportOnIndependentInstancesPreserveAllAcknowledgedRecords()
    {
        using TestLog log = new();
        Task append = Task.WhenAll(Enumerable.Range(1, 20).Select(async index =>
        {
            using AdifLogStore writer = new(log.Path, TimeProvider.System);
            await writer.AppendAsync(new(new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero), $"XX{index}TEST", new(14_060_000)), "XX0TEST");
        }));
        Task import = Task.WhenAll(Enumerable.Range(21, 20).Select(index =>
            new AdifLogbookManager(log.Path, TimeProvider.System).ImportAsync(Record($"XX{index}TEST") + "<EOR>")));
        await Task.WhenAll(append, import);
        Assert.Equal(40, (await log.Manager.ReadAsync()).Records.Count);
    }

    [Fact]
    public async Task DeleteOnlySelectedRecordAndBackupRetentionIsBounded()
    {
        using TestLog log = new();
        await log.Manager.ImportAsync(Record("XX1TEST") + "<EOR>" + Record("XX2TEST") + "<EOR>");
        string id = (await log.Manager.ReadAsync()).Records.First(record => record.Callsign == "XX1TEST").Id;
        await log.Manager.DeleteAsync(id);
        Assert.Equal("XX2TEST", Assert.Single((await log.Manager.ReadAsync()).Records).Callsign);
        for (int index = 0; index < 35; index++) await log.Manager.BackupAsync();
        Assert.Equal(30, log.Manager.ListBackups().Count);
    }

    [Theory]
    [InlineData("<CALL:7>XX1TEST<QSO_DATE:8>20260101<TIME_ON:6>120000<FREQ:2>-1<EOR>")]
    [InlineData("<CALL:7>XX1TEST<QSO_DATE:8>20261301<TIME_ON:6>120000<EOR>")]
    [InlineData("<CALL:7>XX1TEST<QSO_DATE:8>20260101<TIME_ON:6>120000")]
    public void MalformedRecordsAreRejectedInsteadOfSilentlyOmitted(string content) =>
        Assert.Throws<InvalidDataException>(() => AdifDocument.Parse(content));

    private static string Record(string callsign) =>
        $"<CALL:{callsign.Length}>{callsign}<QSO_DATE:8>20260101<TIME_ON:6>120000<FREQ:5>14.06<MODE:2>CW";

    private sealed class TestLog : IDisposable
    {
        private readonly string _directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cwcopilot-logbook-" + Guid.NewGuid().ToString("N"));
        public string Path { get; }
        public AdifLogbookManager Manager { get; }
        public TestLog()
        {
            Path = System.IO.Path.Combine(_directory, "synthetic.adi");
            Manager = new(Path, TimeProvider.System);
        }
        public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
    }
}
