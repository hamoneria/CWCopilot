using System.Globalization;
using System.Net;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Storage.Adif;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace CWCopilot.IntegrationTests;

public sealed class LogbookManagementTests
{
    [Fact]
    public async Task NormalStationImportsDocumentLargerThanControlRequestLimit()
    {
        await using Station station = await Station.StartAsync(training: false);
        string document = string.Concat(Enumerable.Range(0, 900).Select(Record));
        Assert.True(document.Length > 64 * 1024);
        Assert.Equal(900, (await station.Client.ImportLogbookAsync(document)).Changed);
        Assert.Equal(900, (await station.Client.SearchLogbookAsync()).TotalCount);
    }

    [Fact]
    public async Task ProductionApiSupportsSearchPagesEditExportBackupDeleteAndRestoreWithoutRadioControl()
    {
        await using Station station = await Station.StartAsync();
        AgentApiClient client = station.Client;
        string input = string.Concat(Enumerable.Range(0, 115).Select(index => Record(index)));
        LogbookChangeResponse imported = await client.ImportLogbookAsync(input);
        Assert.Equal(115, imported.Changed);
        Assert.Null((await client.GetStatusAsync()).OperatorLease);
        LogbookPage first = await client.SearchLogbookAsync(pageSize: 50);
        LogbookPage second = await client.SearchLogbookAsync(page: 2, pageSize: 50);
        LogbookPage last = await client.SearchLogbookAsync(page: 3, pageSize: 50);
        Assert.True(first.CanEdit);
        Assert.Equal(115, first.TotalCount);
        Assert.Equal(50, first.Entries.Count);
        Assert.Equal(50, second.Entries.Count);
        Assert.Equal(15, last.Entries.Count);
        Assert.Equal(115, first.Entries.Concat(second.Entries).Concat(last.Entries).Select(static record => record.Id).Distinct().Count());
        LogbookPage matching = await client.SearchLogbookAsync("XX10TEST 2026-01-01");
        LogbookRecord entry = Assert.Single(matching.Entries);
        Assert.Equal("XX10TEST", entry.Callsign);
        LogbookBackup backup = await client.CreateLogbookBackupAsync();
        await client.UpdateLogbookRecordAsync(entry.Id, new(entry.StartedAtUtc, entry.Callsign,
            entry.FrequencyMegahertz, entry.Mode, "599", "579", "synthetic note <EOR>"));
        HttpRequestException conflict = await Assert.ThrowsAsync<HttpRequestException>(() => client.DeleteLogbookRecordAsync(entry.Id));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        LogbookExport exported = await client.ExportLogbookAsync("XX10TEST");
        Assert.Equal(1, exported.Count);
        AdifDocumentRecord exportedRecord = Assert.Single(AdifDocument.Parse(exported.Content).Records);
        Assert.Equal("579", exportedRecord.Get("RST_RCVD"));
        Assert.Equal("synthetic note <EOR>", exportedRecord.Get("COMMENT"));
        // Старый API также видит журнал с буквальным тегом внутри комментария.
        Assert.Equal(115, (await client.GetLogbookAsync()).TotalCount);
        await client.DeleteLogbookRecordAsync(exportedRecord.Id);
        Assert.Equal(114, (await client.SearchLogbookAsync()).TotalCount);
        await client.RestoreLogbookBackupAsync(backup.Id);
        Assert.Equal(115, (await client.SearchLogbookAsync()).TotalCount);
        LogbookChangeResponse retry = await client.ImportLogbookAsync(input);
        Assert.Equal(0, retry.Changed);
        Assert.Equal(115, retry.Skipped);
        Assert.True((await client.GetLogbookBackupsAsync()).Count >= 4);
    }

    [Fact]
    public async Task MonitorCanReadAndExportButCannotModifyOrRestore()
    {
        await using Station station = await Station.StartAsync();
        await station.Client.ImportLogbookAsync(Record(1));
        LogbookBackup backup = await station.Client.CreateLogbookBackupAsync();
        using HttpClient monitorHttp = new();
        AgentApiClient monitor = new(monitorHttp, station.Origin, Station.MonitorToken);
        LogbookPage page = await monitor.SearchLogbookAsync();
        LogbookRecord entry = Assert.Single(page.Entries);
        Assert.False(page.CanEdit);
        Assert.Equal(1, (await monitor.ExportLogbookAsync()).Count);
        Assert.NotEmpty(await monitor.GetLogbookBackupsAsync());
        foreach (Func<Task> denied in new Func<Task>[]
                 {
                     async () => await monitor.ImportLogbookAsync(Record(2)),
                     async () => await monitor.DeleteLogbookRecordAsync(entry.Id),
                     async () => await monitor.CreateLogbookBackupAsync(),
                     async () => await monitor.RestoreLogbookBackupAsync(backup.Id),
                     async () => await monitor.UpdateLogbookRecordAsync(entry.Id,
                         new(entry.StartedAtUtc, entry.Callsign, 14.06m, "CW", "599", "599", ""))
                 })
        {
            HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(denied);
            Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        }
        Assert.Single((await station.Client.SearchLogbookAsync()).Entries);
    }

    [Fact]
    public async Task SwitchingStationDoesNotApplyAnOldEditorToTheOtherStationLog()
    {
        await using Station station = await Station.StartAsync();
        await station.Client.ImportLogbookAsync(Record(1));
        LogbookPage original = await station.Client.SearchLogbookAsync();
        LogbookRecord entry = Assert.Single(original.Entries);
        AgentStationProfileStore profiles = station.App.Services.GetRequiredService<AgentStationProfileStore>();
        AgentStationProfilesResponse created = await profiles.CreateAsync("Synthetic second station", AgentStationProfileStore.TrainingModelId);
        string otherId = created.Profiles.Single(profile => profile.Id != original.StationId).Id;
        await profiles.ActivateAsync(otherId);
        using HttpClient secondHttp = new();
        AgentApiClient second = new(secondHttp, station.Origin, Station.Token);
        await second.ImportLogbookAsync(Record(1));
        // Второе окно может обновить тот же AgentApiClient; редактор передаёт собственную область явно.
        await station.Client.SearchLogbookAsync();
        HttpRequestException conflict = await Assert.ThrowsAsync<HttpRequestException>(() => station.Client.DeleteLogbookRecordAsync(entry.Id, original.StationId));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Single((await second.SearchLogbookAsync()).Entries);
        await profiles.ActivateAsync(original.StationId);
        Assert.Single((await station.Client.SearchLogbookAsync()).Entries);
    }

    [Fact]
    public async Task InvalidFileReturnsActionableErrorWithoutPartialImport()
    {
        await using Station station = await Station.StartAsync();
        await station.Client.ImportLogbookAsync(Record(1));
        HttpRequestException exception = await Assert.ThrowsAsync<HttpRequestException>(() =>
            station.Client.ImportLogbookAsync(Record(2) + "<CALL:999>XX3TEST<EOR>"));
        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Single((await station.Client.SearchLogbookAsync()).Entries);
        Assert.DoesNotContain(station.Root, exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string Record(int index)
    {
        string callsign = "XX" + index.ToString(CultureInfo.InvariantCulture) + "TEST";
        return $"<CALL:{callsign.Length}>{callsign}<QSO_DATE:8>20260101<TIME_ON:6>120000<FREQ:5>14.06<MODE:2>CW<EOR>";
    }

    private sealed class Station : IAsyncDisposable
    {
        public const string Token = "synthetic-logbook-operator-00000000000000000000000";
        public const string MonitorToken = "synthetic-logbook-monitor-00000000000000000000000";
        public required string Root { get; init; }
        public required Uri Origin { get; init; }
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public required AgentApiClient Client { get; init; }
        public static async Task<Station> StartAsync(bool training = true)
        {
            string root = Path.Combine(Path.GetTempPath(), "cwcopilot-logbook-api-" + Guid.NewGuid().ToString("N"));
            AgentOptions options = new(new("http://127.0.0.1:0"))
            { AccessToken = Token, MonitorAccessToken = MonitorToken, RemoteAccessEnabled = true };
            WebApplication app = await AgentHostApplication.CreateAsync([], new(root, root, true), options,
                training ? new(Guid.NewGuid().ToString("N"), new("http://127.0.0.1:1"), Token, true) : null);
            await app.StartAsync();
            Uri origin = new(app.Urls.Single());
            HttpClient http = new() { Timeout = TimeSpan.FromSeconds(20) };
            return new() { Root = root, Origin = origin, App = app, Http = http, Client = new(http, origin, Token) };
        }
        public async ValueTask DisposeAsync()
        {
            Http.CancelPendingRequests();
            await App.StopAsync();
            await App.DisposeAsync();
            Http.Dispose();
            Directory.Delete(Root, true);
        }
    }
}
