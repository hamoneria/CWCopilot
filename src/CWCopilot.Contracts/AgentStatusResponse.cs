namespace CWCopilot.Contracts;

public sealed record AgentStatusResponse(
    string ProtocolVersion,
    long Revision,
    DateTimeOffset TimestampUtc,
    AgentRunMode RunMode,
    AgentActivity Activity,
    AgentRadioStatus Radio,
    AgentAudioStatus Audio,
    OperatorLeaseSummary? OperatorLease)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AgentTxMeter? TxMeter { get; init; }
}

// Пиковые отсчёты последней или текущей CW-передачи. Частота VFO не гарантирует частоту TX при SPLIT.
public sealed record AgentTxMeter(DateTimeOffset ObservedAtUtc, long VfoHz, string SplitMode,
    int? PeakPo, int? PeakSwr, int PoSamples, int SwrSamples, bool IsActive)
{
    // Опорные точки шкал из таблицы CI-V IC-7100 (20-4). Между точками оценка линейная.
    public double? PoPercent => PeakPo is int po && PoSamples > 0 && po is >= 0 and <= 255
        ? Math.Round(po <= 143 ? 50d * po / 143 : 50d + 50d * (Math.Min(po, 213) - 143) / 70, 1)
        : null;

    public double? Swr => PeakSwr is int swr && SwrSamples > 0 && PoPercent > 0 && swr is >= 0 and <= 255
        ? Math.Round(swr switch
        {
            <= 48 => 1d + swr / 96d,
            <= 80 => 1.5d + (swr - 48) / 64d,
            _ => 2d + (Math.Min(swr, 120) - 80) / 40d
        }, 2)
        : null;
}
