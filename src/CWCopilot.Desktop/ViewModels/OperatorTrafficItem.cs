using System.Globalization;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop.ViewModels;

public enum OperatorTrafficDirection
{
    Received,
    Transmitted
}

public sealed record OperatorTrafficItem(
    DateTimeOffset Timestamp,
    OperatorTrafficDirection Direction,
    string Text,
    string? Details = null,
    double? WordsPerMinute = null,
    long? FrequencyHz = null,
    bool IsWorkedBefore = false,
    string? WorkedBeforeReason = null,
    string? WorkedBeforeLabel = null)
{
    public string TimeText => Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public string DirectionText => Direction == OperatorTrafficDirection.Transmitted ? "TX" : "RX";

    public string FrequencyText => FrequencyHz is long frequency
        ? $"{(frequency / 1_000_000d).ToString("0.000###", CultureInfo.CurrentCulture)} MHz"
        : UiText.Get("FrequencyUnknown");

    public string MetadataText => string.IsNullOrWhiteSpace(Details)
        ? FrequencyText
        : $"{FrequencyText} · {Details}";

    public bool IsTransmitted => Direction == OperatorTrafficDirection.Transmitted;

    public bool IsReceived => Direction == OperatorTrafficDirection.Received;

    public bool HasWorkedBeforeReason =>
        !string.IsNullOrWhiteSpace(WorkedBeforeReason);

    public string WorkedBeforeText => !string.IsNullOrWhiteSpace(WorkedBeforeLabel)
        ? WorkedBeforeLabel
        : IsWorkedBefore
            ? UiText.Get("WorkedBeforeBadge")
            : string.Empty;
}
