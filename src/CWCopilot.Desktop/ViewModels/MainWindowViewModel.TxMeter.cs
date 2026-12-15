using System.Globalization;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private string _splitDisplay = "";
    private TxMeterPresentation? _txMeter;

    public string SplitDisplay
    {
        get => _splitDisplay;
        private set => SetField(ref _splitDisplay, value);
    }

    public TxMeterPresentation? TxMeter
    {
        get => _txMeter;
        private set => SetField(ref _txMeter, value);
    }

    private void ApplyMeterStatus(AgentStatusResponse status)
    {
        SplitDisplay = status.Radio.ConnectionState == AgentDeviceConnectionState.Connected &&
            !status.Radio.IsTransmitting && status.Radio.SplitMode is { } split ? DescribeSplit(split) : "";
        TxMeter = status.TxMeter is { } meter ? PresentTxMeter(meter) : null;
    }

    private static string DescribeSplit(string mode) => mode switch
    {
        "Simplex" => UiText.Get("MeterSplitOff"),
        "Split" => UiText.Format("MeterOffset", "SPLIT"),
        "DupMinus" => UiText.Format("MeterOffset", "DUP-"),
        "DupPlus" => UiText.Format("MeterOffset", "DUP+"),
        _ => UiText.Get("MeterSplitUnknown")
    };

    internal static TxMeterPresentation PresentTxMeter(AgentTxMeter meter)
    {
        string title = UiText.Get(meter.IsActive ? "MeterActive" : "MeterLast");
        string utc = meter.ObservedAtUtc.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        string swr = meter.Swr is not double ratio ? "-" : ratio >= 3 ? "≥3" : $"≈{ratio:0.0#}";
        string values = meter.PoPercent switch
        {
            null => UiText.Get("MeterNoData"),
            0 => UiText.Get("MeterZero"),
            double percent => UiText.Format("MeterValues", percent >= 100 ? "≥100%" : $"≈{percent:0.#}%", swr)
        };
        return new(title, values, $"{utc} UTC · VFO {FormatFrequency(meter.VfoHz)}",
            DescribeSplit(meter.SplitMode),
            UiText.Format("MeterSamples", meter.PoSamples, meter.SwrSamples),
            meter.PoPercent is not > 0 || meter.Swr is null or >= 3 || meter.SplitMode != "Simplex");
    }
}

public sealed record TxMeterPresentation(string Title, string Values, string TimeAndFrequency,
    string Split, string Samples, bool Warning);
