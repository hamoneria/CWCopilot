using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Radio;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.Agent;

public enum StationQsoLogOwner { StationAssistant, TransmittingClient }

public sealed record StationSessionDocument(
    int Version,
    StationSessionSnapshot Snapshot,
    QsoAssistantSnapshot? Qso,
    StationAutomationSettings? Automation,
    StationQsoLogOwner LogOwner = StationQsoLogOwner.StationAssistant)
{
    public const int CurrentVersion = 1;
}

/// <summary>Приватная сохранённая сессия. Загрузка не подтверждает TX и не запускает автоматический режим.</summary>
public sealed class StationSessionStore(string machineSettingsDirectory) : IDisposable
{
    public const int MaximumDocumentBytes = 2 * 1024 * 1024;
    public const int MaximumHistoryEntries = 512;
    public const int MaximumExpectations = 32;
    public const int MaximumTextLength = 4096;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        MaxDepth = 32,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };
    private readonly string _directory = Path.Combine(Path.GetFullPath(machineSettingsDirectory), "station-sessions");
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<StationSessionDocument?> LoadAsync(string profileId, CancellationToken cancellationToken = default)
    {
        ValidateProfileId(profileId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await ReadCoreAsync(GetPath(profileId), profileId, cancellationToken).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(StationSessionDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        Validate(document, document.Snapshot?.StationProfileId);
        byte[] bytes;
        try { bytes = JsonSerializer.SerializeToUtf8Bytes(document, JsonOptions); }
        catch (JsonException) { throw InvalidDocument(); }
        if (bytes.Length > MaximumDocumentBytes) throw InvalidDocument();
        // Отделяем сохраняемый снимок от изменяемых коллекций вызывающей стороны.
        document = JsonSerializer.Deserialize<StationSessionDocument>(bytes, JsonOptions) ?? throw InvalidDocument();
        Validate(document, document.Snapshot.StationProfileId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            string profileId = document.Snapshot.StationProfileId;
            string path = GetPath(profileId);
            await using FileStream fileLock = await AcquireLockAsync(path, cancellationToken).ConfigureAwait(false);
            // Повреждённый файл сохраняем для диагностики: обычное Save не может его затереть.
            StationSessionDocument? existing = await ReadCoreAsync(path, profileId, cancellationToken).ConfigureAwait(false);
            if (existing is not null && existing.Snapshot.Revision > document.Snapshot.Revision)
                throw new InvalidDataException("Сохранённая сессия новее записываемого состояния. Обновите состояние станции.");
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await using (FileStream output = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
                File.Move(temporary, path, true);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { _gate.Release(); }
    }

    private static async Task<StationSessionDocument?> ReadCoreAsync(string path, string profileId, CancellationToken cancellationToken)
    {
        if (!File.Exists(path)) return null;
        try
        {
            await using FileStream input = new(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
            if (input.Length is <= 0 or > MaximumDocumentBytes) throw InvalidDocument();
            using MemoryStream buffer = new((int)input.Length);
            byte[] block = new byte[16 * 1024];
            int count;
            while ((count = await input.ReadAsync(block, cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (buffer.Length + count > MaximumDocumentBytes) throw InvalidDocument();
                await buffer.WriteAsync(block.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            }
            ReadOnlyMemory<byte> json = buffer.GetBuffer().AsMemory(0, (int)buffer.Length);
            using JsonDocument parsed = JsonDocument.Parse(json, new() { MaxDepth = 32 });
            RejectDuplicateProperties(parsed.RootElement);
            StationSessionDocument? result = parsed.Deserialize<StationSessionDocument>(JsonOptions);
            if (result is null) throw InvalidDocument();
            Validate(result, profileId);
            return result;
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException or NotSupportedException)
        { throw InvalidDocument(); }
    }

    public async Task<StationSessionDocument> RecoverAsync(StationSessionDocument replacement, string diagnosticsDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        Validate(replacement, replacement.Snapshot.StationProfileId);
        string diagnostics = Path.GetFullPath(diagnosticsDirectory);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(_directory);
            Directory.CreateDirectory(diagnostics);
            string profileId = replacement.Snapshot.StationProfileId;
            string path = GetPath(profileId);
            await using FileStream fileLock = await AcquireLockAsync(path, cancellationToken).ConfigureAwait(false);
            try
            {
                StationSessionDocument? existing = await ReadCoreAsync(path, profileId, cancellationToken).ConfigureAwait(false);
                if (existing is not null && existing.Snapshot.Revision >= replacement.Snapshot.Revision)
                    replacement = replacement with { Snapshot = replacement.Snapshot with { Revision = checked(existing.Snapshot.Revision + 1) } };
            }
            catch (InvalidDataException) { /* Повреждённый оригинал переносится целиком, без чтения или исправления. */ }
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(replacement, JsonOptions);
            if (bytes.Length > MaximumDocumentBytes) throw InvalidDocument();
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string archive = Path.Combine(diagnostics, "session-recovery-" + Guid.NewGuid().ToString("N") + ".json");
            bool archived = false;
            try
            {
                await using (FileStream output = new(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await output.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(path))
                {
                    File.Move(path, archive, overwrite: false);
                    archived = true;
                }
                // После архивации завершаем замену даже при закрытии окна клиента.
                File.Move(temporary, path, overwrite: false);
                return replacement;
            }
            catch
            {
                if (archived && !File.Exists(path)) File.Move(archive, path, overwrite: false);
                throw;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { _gate.Release(); }
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw InvalidDocument();
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (JsonElement value in element.EnumerateArray()) RejectDuplicateProperties(value);
    }

    private static void Validate(StationSessionDocument document, string? expectedProfileId)
    {
        if (document.Version != StationSessionDocument.CurrentVersion || !Enum.IsDefined(document.LogOwner) || document.Snapshot is not { } snapshot ||
            snapshot.StationProfileId != expectedProfileId) throw InvalidDocument();
        ValidateProfileId(snapshot.StationProfileId);
        if (snapshot.Revision is < 0 or long.MaxValue || !Enum.IsDefined(snapshot.Mode) || !Enum.IsDefined(snapshot.RunState) ||
            !ValidText(snapshot.Phase, 128) || !ValidText(snapshot.Stage, 512) || !ValidText(snapshot.DraftText, MaximumTextLength) ||
            !ValidOptionalText(snapshot.RemoteCallsign, 32) || !ValidOptionalText(snapshot.ReceivedRst, 16) ||
            !ValidOptionalText(snapshot.SentRst, 16) || !ValidOptionalText(snapshot.ErrorCode, 512) ||
            !ValidOptionalText(snapshot.StageDetail, MaximumTextLength) || !ValidOptionalText(snapshot.TransmitText, MaximumTextLength) ||
            snapshot.CqCallsSent is < 0 or > 3 || snapshot.CqCycleNumber is < 1 or > 10_000 ||
            snapshot.AutomaticTransmitAttempts is < 0 or > AgentProtocol.MaximumCqRobotTransmissionsPerSession ||
            snapshot.AiRequestsUsed is < 0 or > 100 || snapshot.AiRequestsRemaining is < 0 or > 100 ||
            snapshot.AiRequestsRemaining is { } remaining && remaining + snapshot.AiRequestsUsed > 100 ||
            snapshot.AiConversationStyle is not (null or "formal" or "chat" or "custom") ||
            snapshot.History is null || snapshot.History.Count > MaximumHistoryEntries ||
            snapshot.Expectations is null || snapshot.Expectations.Count > MaximumExpectations) throw InvalidDocument();
        long lastSequence = -1;
        foreach (StationSessionExchange entry in snapshot.History)
        {
            if (entry is null || entry.Sequence == long.MaxValue || entry.Sequence <= lastSequence || !ValidText(entry.Text, MaximumTextLength) ||
                entry.FrequencyHz is < 0 or > RadioFrequency.MaximumHertz) throw InvalidDocument();
            lastSequence = entry.Sequence;
        }
        if (snapshot.Expectations.Any(static expectation => expectation is null || !ValidText(expectation.Text, MaximumTextLength)))
            throw InvalidDocument();
        if (snapshot.Decisions is { } decisions)
        {
            if (decisions.Count > 256) throw InvalidDocument();
            long sequence = 0;
            foreach (StationAutomationDecision item in decisions)
            {
                if (item is null || item.Sequence <= sequence || item.Sequence == long.MaxValue ||
                    !ValidText(item.Code, 128) || !ValidText(item.Explanation, 1024) || !ValidOptionalText(item.Callsign, 32))
                    throw InvalidDocument();
                sequence = item.Sequence;
            }
        }
        if (document.Qso is { } qso)
        {
            try { _ = StandardQsoAssistant.RestoreState(qso.Operator, qso); }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException) { throw InvalidDocument(); }
        }
        if (document.Automation is { } settings) ValidateAutomation(settings);
        if (snapshot.Automation is { } displayedSettings) ValidateAutomation(displayedSettings);
    }

    public static void ValidateAutomation(StationAutomationSettings settings)
    {
        if (settings.FrequencyHz is < RadioFrequency.MinimumHertz or > RadioFrequency.MaximumHertz ||
            settings.RfPowerLevel is < 0 or > AgentProtocol.MaximumRfPowerLevel ||
            settings.WordsPerMinute is < AgentProtocol.MinimumCwWordsPerMinute or > AgentProtocol.MaximumCwWordsPerMinute ||
            settings.SessionDurationSeconds is < 30 or > AgentProtocol.MaximumQsoRobotSessionDurationSeconds ||
            settings.MaximumCqCalls is < 1 or > 3 || settings.ListenBeforeTransmitSeconds is < 0 or > 3600 ||
            settings.ReplyWaitSeconds is < 5 or > 120 || settings.ListenBetweenCqCyclesSeconds is < 5 or > 7200 ||
            settings.MaximumTotalTransmissions is < 1 or > AgentProtocol.MaximumCqRobotTransmissionsPerSession ||
            settings.WorkedBeforeWindowHours is < 0 or > WorkedBeforePolicy.MaximumPersistedWindowHours ||
            settings.ExchangeTimeoutSeconds is < 5 or > 300 || settings.ClosingTimeoutSeconds is < 5 or > 300 ||
            settings.MaximumPhaseRetries is < 0 or > 5 || settings.CooldownSeconds is < 1 or > 300 ||
            settings.MaximumAiMessages is < 1 or > AgentProtocol.MaximumAutomaticTransmissionsPerSession ||
            settings.MaximumAiHistoryTurns is < 1 or > 20 || !ValidOptionalText(settings.RemoteCallsign, 32)) throw InvalidDocument();
        StationAutomationSchedulePolicy.Validate(settings.Schedule, settings.Correspondents);
    }

    private string GetPath(string profileId) => Path.Combine(_directory,
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profileId))) + ".json");

    private static void ValidateProfileId(string? profileId)
    {
        if (string.IsNullOrWhiteSpace(profileId) || profileId.Length > 128 || profileId.Any(char.IsControl)) throw InvalidDocument();
    }
    private static bool ValidText(string? value, int maximumLength) => value is not null && value.Length <= maximumLength &&
        !value.Any(static character => char.IsControl(character) && character is not ('\r' or '\n' or '\t'));
    private static bool ValidOptionalText(string? value, int maximumLength) => value is null || ValidText(value, maximumLength);

    private static async Task<FileStream> AcquireLockAsync(string path, CancellationToken cancellationToken)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { return new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromSeconds(15))
            { await Task.Delay(25, cancellationToken).ConfigureAwait(false); }
        }
    }

    private static InvalidDataException InvalidDocument() =>
        new("Не удалось прочитать или сохранить сессию станции: файл повреждён, несовместим или превышает допустимый размер. Исходный файл сохранён.");

    public void Dispose() => _gate.Dispose();
}
