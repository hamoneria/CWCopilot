using System.Text.Json.Nodes;
using CWCopilot.Agent;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;

namespace CWCopilot.UnitTests;

public sealed class StationSessionStoreTests
{
    [Fact]
    public async Task ExplicitRecoveryArchivesOriginalAndAlwaysAdvancesRevision()
    {
        using TestDirectory directory = new();
        using StationSessionStore store = new(directory.Path);
        StationSessionDocument original = CreateDocument(revision: 9);
        await store.SaveAsync(original);
        string raw = await File.ReadAllTextAsync(directory.DocumentPath);
        string diagnostics = System.IO.Path.Combine(directory.Path, "diagnostics");
        StationSessionDocument recovered = await store.RecoverAsync(CreateDocument(revision: 1), diagnostics);
        Assert.Equal(10, recovered.Snapshot.Revision);
        Assert.Equal(10, (await store.LoadAsync("synthetic-one"))!.Snapshot.Revision);
        Assert.Equal(raw, await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(diagnostics, "session-recovery-*.json"))));
        await File.WriteAllTextAsync(directory.DocumentPath, "{broken");
        await store.RecoverAsync(CreateDocument(revision: 11), diagnostics);
        Assert.Equal(2, Directory.GetFiles(diagnostics, "session-recovery-*.json").Length);
        Assert.Contains(Directory.GetFiles(diagnostics, "session-recovery-*.json"), file => File.ReadAllText(file) == "{broken");
    }

    [Fact]
    public async Task FailedOrCancelledRecoveryDoesNotTouchOriginal()
    {
        using TestDirectory directory = new();
        using StationSessionStore store = new(directory.Path);
        await store.SaveAsync(CreateDocument());
        await File.WriteAllTextAsync(directory.DocumentPath, "{broken");
        string destination = System.IO.Path.Combine(directory.Path, "diagnostics");
        await File.WriteAllTextAsync(destination, "destination is a file");
        await Assert.ThrowsAsync<IOException>(() => store.RecoverAsync(CreateDocument(revision: 2), destination));
        Assert.Equal("{broken", await File.ReadAllTextAsync(directory.DocumentPath));
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.RecoverAsync(CreateDocument(revision: 2),
            destination + "-valid", cancelled.Token));
        Assert.Equal("{broken", await File.ReadAllTextAsync(directory.DocumentPath));
    }

    [Fact]
    public async Task RestartPreservesPendingQsoHistoryDraftAndSettingsWithoutResumingAnything()
    {
        using TestDirectory directory = new();
        StationSessionDocument original = CreateDocument();
        using (StationSessionStore first = new(directory.Path)) await first.SaveAsync(original);
        using StationSessionStore restarted = new(directory.Path);
        StationSessionDocument loaded = Assert.IsType<StationSessionDocument>(await restarted.LoadAsync("synthetic-one"));
        Assert.Equal(original.Version, loaded.Version);
        Assert.Equal(original.Qso, loaded.Qso);
        Assert.Equal(original.Automation, loaded.Automation);
        Assert.Equal(original.Snapshot.Revision, loaded.Snapshot.Revision);
        Assert.Equal(original.Snapshot.DraftText, loaded.Snapshot.DraftText);
        Assert.Equal(original.Snapshot.History, loaded.Snapshot.History);
        Assert.Equal(original.Snapshot.Expectations, loaded.Snapshot.Expectations);
        Assert.Equal(StationSessionRunState.Running, loaded.Snapshot.RunState);
        // Хранилище только возвращает данные. Переход в Paused и новое разрешение TX выполняет сервер сессии.
        StandardQsoAssistant restored = StandardQsoAssistant.RestoreState(new OperatorProfile("XX0TEST"), loaded.Qso!);
        Assert.Equal(original.Qso!.Phase, restored.Phase);
        Assert.Equal(original.Qso.PendingSuggestion, restored.PendingSuggestion);
        string filename = System.IO.Path.GetFileNameWithoutExtension(directory.DocumentPath);
        Assert.Equal(64, filename.Length);
        Assert.All(filename, character => Assert.True(char.IsAsciiHexDigit(character)));
        Assert.DoesNotContain("synthetic", filename, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StationsAreIsolatedAndProfileIdCannotEscapeStorageDirectory()
    {
        using TestDirectory directory = new();
        using StationSessionStore store = new(directory.Path);
        Assert.Null(await store.LoadAsync("synthetic-one"));
        await store.SaveAsync(CreateDocument());
        StationSessionDocument other = CreateDocument("../synthetic-two", 3);
        await store.SaveAsync(other);
        Assert.Equal(1, (await store.LoadAsync("synthetic-one"))!.Snapshot.Revision);
        Assert.Equal(3, (await store.LoadAsync("../synthetic-two"))!.Snapshot.Revision);
        Assert.Null(await store.LoadAsync("synthetic-three"));
        Assert.Equal(2, Directory.EnumerateFiles(directory.SessionDirectory, "*.json").Count());
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.json", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task TornTemporarySaveDoesNotReplaceLastCompleteDocument()
    {
        using TestDirectory directory = new();
        using (StationSessionStore first = new(directory.Path)) await first.SaveAsync(CreateDocument());
        string interrupted = directory.DocumentPath + ".interrupted.tmp";
        await File.WriteAllTextAsync(interrupted, "{\"version\":1,\"snapshot\":");
        using StationSessionStore restarted = new(directory.Path);
        Assert.Equal(1, (await restarted.LoadAsync("synthetic-one"))!.Snapshot.Revision);
        await restarted.SaveAsync(CreateDocument(revision: 2));
        Assert.Equal(2, (await restarted.LoadAsync("synthetic-one"))!.Snapshot.Revision);
        Assert.True(File.Exists(interrupted));
    }

    [Fact]
    public async Task CancelledSaveWhileFileIsLockedLeavesPriorDocumentIntact()
    {
        using TestDirectory directory = new();
        using StationSessionStore store = new(directory.Path);
        await store.SaveAsync(CreateDocument());
        string original = await File.ReadAllTextAsync(directory.DocumentPath);
        using (FileStream held = new(directory.DocumentPath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (CancellationTokenSource cancelled = new(TimeSpan.FromMilliseconds(50)))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(CreateDocument(revision: 2), cancelled.Token));
        Assert.Equal(original, await File.ReadAllTextAsync(directory.DocumentPath));
        await store.SaveAsync(CreateDocument(revision: 2));
        Assert.Equal(2, (await store.LoadAsync("synthetic-one"))!.Snapshot.Revision);
    }

    [Fact]
    public async Task CorruptedExistingFileCannotBeSilentlyResetBySave()
    {
        using TestDirectory directory = new();
        using StationSessionStore store = new(directory.Path);
        await store.SaveAsync(CreateDocument());
        const string corrupt = "{\"version\":1,\"snapshot\":";
        await File.WriteAllTextAsync(directory.DocumentPath, corrupt);
        InvalidDataException readFailure = await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync("synthetic-one"));
        InvalidDataException writeFailure = await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(CreateDocument(revision: 2)));
        Assert.Equal(corrupt, await File.ReadAllTextAsync(directory.DocumentPath));
        Assert.DoesNotContain(directory.Path, readFailure.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(directory.Path, writeFailure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task StrictSchemaRejectsMissingUnknownDuplicateVersionAndWrongProfileFields()
    {
        using TestDirectory directory = new();
        using StationSessionStore store = new(directory.Path);
        await store.SaveAsync(CreateDocument());
        string original = await File.ReadAllTextAsync(directory.DocumentPath);
        List<string> invalid =
        [
            original.Replace("\"version\": 1", "\"version\": 99", StringComparison.Ordinal),
            original.Replace("\"version\": 1", "\"version\": 1,\"Version\":1", StringComparison.Ordinal),
            original.Replace("synthetic-one", "synthetic-other", StringComparison.Ordinal),
            original.Replace("\"mode\": \"SemiAutomatic\"", "\"mode\": 1", StringComparison.Ordinal)
        ];
        JsonObject missing = JsonNode.Parse(original)!.AsObject();
        Assert.True(missing.Remove("qso"));
        invalid.Add(missing.ToJsonString());
        JsonObject unknown = JsonNode.Parse(original)!.AsObject();
        unknown["futureSchemaField"] = true;
        invalid.Add(unknown.ToJsonString());
        JsonObject nullHistory = JsonNode.Parse(original)!.AsObject();
        nullHistory["snapshot"]!["history"] = null;
        invalid.Add(nullHistory.ToJsonString());
        foreach (string content in invalid)
        {
            await File.WriteAllTextAsync(directory.DocumentPath, content);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync("synthetic-one"));
            Assert.Equal(content, await File.ReadAllTextAsync(directory.DocumentPath));
        }
    }

    [Fact]
    public async Task OversizedDocumentsAndHistoryAreRejectedWithoutOverwriting()
    {
        using TestDirectory directory = new();
        using StationSessionStore store = new(directory.Path);
        StationSessionDocument valid = CreateDocument();
        await store.SaveAsync(valid);
        string original = await File.ReadAllTextAsync(directory.DocumentPath);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(valid with
        {
            Snapshot = valid.Snapshot with { DraftText = new string('E', StationSessionStore.MaximumTextLength + 1) }
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(valid with
        {
            Snapshot = valid.Snapshot with
            {
                History = Enumerable.Range(1, StationSessionStore.MaximumHistoryEntries + 1)
                .Select(index => new StationSessionExchange(index, DateTimeOffset.UnixEpoch, true, "E", true, 14_060_000)).ToArray()
            }
        }));
        Assert.Equal(original, await File.ReadAllTextAsync(directory.DocumentPath));
        await File.WriteAllBytesAsync(directory.DocumentPath, new byte[StationSessionStore.MaximumDocumentBytes + 1]);
        await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync("synthetic-one"));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(valid));
    }

    [Fact]
    public async Task StaleStoreInstanceCannotOverwriteNewerRevision()
    {
        using TestDirectory directory = new();
        using StationSessionStore first = new(directory.Path);
        using StationSessionStore second = new(directory.Path);
        await first.SaveAsync(CreateDocument());
        await second.SaveAsync(CreateDocument(revision: 3));
        await Assert.ThrowsAsync<InvalidDataException>(() => first.SaveAsync(CreateDocument(revision: 2)));
        Assert.Equal(3, (await first.LoadAsync("synthetic-one"))!.Snapshot.Revision);
    }

    [Fact]
    public async Task InconsistentQsoAndUnsafeAutomationSettingsCannotBePersisted()
    {
        using TestDirectory directory = new();
        using StationSessionStore store = new(directory.Path);
        StationSessionDocument valid = CreateDocument();
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(valid with
        { Qso = valid.Qso! with { RemoteCallsign = "XX0TEST" } }));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(valid with
        { Automation = valid.Automation! with { RfPowerLevel = 256 } }));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(valid with
        { Snapshot = valid.Snapshot with { History = [valid.Snapshot.History[0], valid.Snapshot.History[0]] } }));
        Assert.Null(await store.LoadAsync("synthetic-one"));
    }

    private static StationSessionDocument CreateDocument(string profileId = "synthetic-one", long revision = 1)
    {
        StandardQsoAssistant assistant = new(new OperatorProfile("XX0TEST"), requireTurnEnd: true);
        assistant.ProcessReceived("CQ DE XX1TEST K");
        StationSessionSnapshot snapshot = new(profileId, revision, AgentRunMode.SemiAutomatic,
            StationSessionRunState.Running, assistant.Phase.ToString(), "Ответ подготовлен", "XX1TEST",
            assistant.PendingSuggestion!.Text, null, null, DateTimeOffset.UnixEpoch, null, false,
            [new(1, DateTimeOffset.UnixEpoch, true, "CQ DE XX1TEST K", true, 14_060_000)],
            [new(false, "XX1TEST DE XX0TEST K")]);
        return new(StationSessionDocument.CurrentVersion, snapshot, assistant.ExportState(), new(14_060_000));
    }

    private sealed class TestDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cwcopilot-session-" + Guid.NewGuid().ToString("N"));
        public string SessionDirectory => System.IO.Path.Combine(Path, "station-sessions");
        public string DocumentPath => Directory.EnumerateFiles(SessionDirectory, "*.json").Single();
        public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
    }
}
