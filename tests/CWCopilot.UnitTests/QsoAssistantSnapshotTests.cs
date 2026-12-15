using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.Application.Qso;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;

namespace CWCopilot.UnitTests;

public sealed class QsoAssistantSnapshotTests
{
    private static readonly OperatorProfile Profile = new("XX0TEST", "TEST", "TESTVILLE", "AA00AA");
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryRealStageRoundTripsAndContinuesToCompletion(bool caller)
    {
        HashSet<QsoPhase> stages = [];
        StandardQsoAssistant assistant = Restart(new(Profile, requireTurnEnd: true), stages);
        if (caller)
        {
            assistant.PrepareOutgoingCq();
            assistant = Restart(assistant, stages);
            assistant.UpdatePendingText("CQ DE XX0TEST K");
            assistant = Restart(assistant, stages);
            assistant.ConfirmSent(assistant.PendingSuggestion!);
            assistant = Restart(assistant, stages);
            // Повтор CQ тоже должен сохранять факт исходящего вызова.
            assistant.PrepareOutgoingCq();
            assistant = Restart(assistant, stages);
            assistant.ConfirmSent(assistant.PendingSuggestion!);
            assistant = Restart(assistant, stages);
            assistant.ProcessReceived("XX0TEST DE XX1TEST K");
        }
        else
        {
            assistant.ProcessReceived("CQ DE XX1TEST K");
            assistant = Restart(assistant, stages);
            assistant.UpdatePendingText("XX1TEST DE XX0TEST K");
            assistant = Restart(assistant, stages);
            assistant.ConfirmSent(assistant.PendingSuggestion!);
            assistant = Restart(assistant, stages);
            assistant.ProcessReceived("XX0TEST DE XX1TEST RST 579 BK");
        }
        assistant = Restart(assistant, stages);
        assistant.UpdatePendingText("XX1TEST DE XX0TEST R UR RST 559 559 NAME TEST BK");
        assistant = Restart(assistant, stages);
        Assert.Contains("RST 559", assistant.PendingSuggestion!.Text, StringComparison.Ordinal);
        assistant.ConfirmSent(assistant.PendingSuggestion!);
        assistant = Restart(assistant, stages);
        Assert.Equal("559", assistant.SentRst);
        assistant.ProcessReceived(caller ? "XX0TEST DE XX1TEST RST 579 BK" : "XX0TEST DE XX1TEST TU 73 SK");
        assistant = Restart(assistant, stages);
        assistant.UpdatePendingText("XX1TEST DE XX0TEST TNX TU 73 SK");
        assistant = Restart(assistant, stages);
        assistant.ConfirmSent(assistant.PendingSuggestion!);
        assistant = Restart(assistant, stages);
        Assert.Equal(QsoPhase.Completed, assistant.Phase);
        Assert.Equal("579", assistant.ReceivedRst);
        Assert.Equal("XX1TEST", assistant.RemoteCallsign);
        Assert.Null(assistant.PendingSuggestion);
        assistant.PrepareClosingRepeat("XX0TEST DE XX1TEST TU 73 SK");
        assistant = Restart(assistant, stages);
        assistant.ConfirmSent(assistant.PendingSuggestion!);
        assistant = Restart(assistant, stages);
        Assert.Equal(QsoPhase.Completed, assistant.Phase);
        assistant.Reset();
        assistant = Restart(assistant, stages);
        Assert.Equal(QsoPhase.Listening, assistant.Phase);
        Assert.Null(assistant.RemoteCallsign);
        Assert.Null(assistant.ReceivedRst);
        Assert.Equal(7, stages.Count);
        Assert.Contains(caller ? QsoPhase.AwaitingCallAnswer : QsoPhase.AwaitingExchange, stages);
    }

    [Fact]
    public void RestoredPolicyRetainsDirectedStartAndRequiresCompleteReceivedTurn()
    {
        StandardQsoAssistant assistant = Restart(new(Profile, "579", allowDirectedStart: true, requireTurnEnd: true), []);
        Assert.Null(assistant.ProcessReceived("XX0TEST DE XX1TEST"));
        QsoSuggestion exchange = Assert.IsType<QsoSuggestion>(assistant.ProcessReceived("XX0TEST DE XX1TEST K"));
        Assert.Contains("RST 579 579", exchange.Text, StringComparison.Ordinal);
        Assert.Equal(QsoPhase.AwaitingExchangeConfirmation, assistant.Phase);
        StandardQsoAssistant restored = Restart(assistant, []);
        Assert.NotNull(restored.PendingSuggestion);
        Assert.Equal(QsoPhase.AwaitingExchangeConfirmation, restored.Phase);
        Assert.True(restored.PendingSuggestion.RequiresConfirmation);
        Assert.Null(restored.ExportState().SentRst);
    }

    [Fact]
    public void AChangedOperatorProfileCannotReuseAnOldPreparedExchange()
    {
        StandardQsoAssistant assistant = new(Profile);
        assistant.ProcessReceived("CQ DE XX1TEST K");
        foreach (OperatorProfile other in new[]
                 {
                     new OperatorProfile("XX2TEST", "TEST", "TESTVILLE", "AA00AA"),
                     new OperatorProfile("XX0TEST", "OTHER", "TESTVILLE", "AA00AA"),
                     new OperatorProfile("XX0TEST", "TEST", "OTHER", "AA00AA"),
                     new OperatorProfile("XX0TEST", "TEST", "TESTVILLE", "AA01AA")
                 })
            Assert.Throws<InvalidDataException>(() => StandardQsoAssistant.RestoreState(other, assistant.ExportState()));
    }

    [Fact]
    public void CorruptSnapshotsCannotInventAStageReportOrPendingTransmission()
    {
        StandardQsoAssistant assistant = new(Profile);
        assistant.ProcessReceived("CQ DE XX1TEST K");
        QsoAssistantSnapshot valid = assistant.ExportState();
        QsoAssistantSnapshot[] damaged =
        [
            valid with { Version = 0 },
            valid with { Version = QsoAssistantSnapshot.CurrentVersion + 1 },
            valid with { Phase = (QsoPhase)123 },
            valid with { Phase = QsoPhase.Completed },
            valid with { Operator = null! },
            valid with { RemoteCallsign = null },
            valid with { RemoteCallsign = "XX0TEST" },
            valid with { RemoteCallsign = "XX1?EST" },
            valid with { RemoteCallsign = "XX1TEST XX2TEST" },
            valid with { ReceivedRst = "599" },
            valid with { SentRst = "599" },
            valid with { OutgoingCq = true },
            valid with { PendingSuggestion = null },
            valid with { PendingSuggestion = valid.PendingSuggestion! with { Kind = QsoSuggestionKind.CloseQso } },
            valid with { PendingSuggestion = valid.PendingSuggestion! with { RemoteCallsign = "XX2TEST" } },
            valid with { PendingSuggestion = valid.PendingSuggestion! with { RequiresConfirmation = false } },
            valid with { PendingSuggestion = valid.PendingSuggestion! with { Text = "XX2TEST DE XX0TEST K" } },
            valid with { PendingSuggestion = valid.PendingSuggestion! with { Text = new string('E', 4097) } },
            valid with { Policy = null! },
            valid with { Policy = valid.Policy with { DefaultRst = "999" } }
        ];
        foreach (QsoAssistantSnapshot snapshot in damaged)
            Assert.Throws<InvalidDataException>(() => StandardQsoAssistant.RestoreState(Profile, snapshot));
    }

    [Fact]
    public void ReceivedAndSentReportsMustBeNormalizedAndValid()
    {
        StandardQsoAssistant assistant = new(Profile);
        assistant.ConfirmSent(assistant.ProcessReceived("CQ DE XX1TEST K")!);
        assistant.ConfirmSent(assistant.ProcessReceived("XX0TEST DE XX1TEST RST 579 BK")!);
        QsoAssistantSnapshot valid = assistant.ExportState();
        foreach (string damaged in new[] { "999", "500", "5NN", "59", "599 579", "" })
        {
            Assert.Throws<InvalidDataException>(() => StandardQsoAssistant.RestoreState(Profile, valid with { ReceivedRst = damaged }));
            Assert.Throws<InvalidDataException>(() => StandardQsoAssistant.RestoreState(Profile, valid with { SentRst = damaged }));
        }
        Assert.Throws<InvalidDataException>(() => StandardQsoAssistant.RestoreState(Profile, valid with { ReceivedRst = null }));
    }

    [Fact]
    public void MissingJsonStateCannotSilentlyBecomeDefaultListeningSession()
    {
        string json = JsonSerializer.Serialize(new StandardQsoAssistant(Profile).ExportState(), Options);
        Dictionary<string, JsonElement> fields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json, Options)!;
        foreach (string property in fields.Keys)
        {
            Dictionary<string, JsonElement> incomplete = new(fields, StringComparer.Ordinal);
            incomplete.Remove(property);
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<QsoAssistantSnapshot>(JsonSerializer.Serialize(incomplete, Options), Options));
        }
    }

    private static StandardQsoAssistant Restart(StandardQsoAssistant source, HashSet<QsoPhase> stages)
    {
        QsoAssistantSnapshot before = source.ExportState();
        string json = JsonSerializer.Serialize(before, Options);
        QsoAssistantSnapshot persisted = JsonSerializer.Deserialize<QsoAssistantSnapshot>(json, Options)!;
        StandardQsoAssistant restored = StandardQsoAssistant.RestoreState(Profile, persisted);
        Assert.Equal(before, restored.ExportState());
        Assert.Equal(source.PreviewRemainingTransmissions(), restored.PreviewRemainingTransmissions());
        Assert.Equal(source.PendingSuggestion, restored.PendingSuggestion);
        stages.Add(restored.Phase);
        return restored;
    }
}
