using System.Text.Json;
using CWCopilot.Agent;
using CWCopilot.Contracts;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Radio.Icom;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.UnitTests;

public sealed class Icom7100TxMeterTests
{
    [Theory]
    [InlineData(0, 0, Icom7100SplitMode.Simplex)]
    [InlineData(1, 0.3, Icom7100SplitMode.Split)]
    [InlineData(143, 50, Icom7100SplitMode.DupMinus)]
    [InlineData(178, 75, Icom7100SplitMode.DupPlus)]
    [InlineData(213, 100, Icom7100SplitMode.Unknown)]
    [InlineData(255, 100, Icom7100SplitMode.Simplex)]
    public void PoUsesMeterScaleAndNotConfiguredPower(int raw, double expected, Icom7100SplitMode mode)
    {
        byte split = mode switch
        {
            Icom7100SplitMode.Simplex => 0,
            Icom7100SplitMode.Split => 1,
            Icom7100SplitMode.DupMinus => 0x11,
            Icom7100SplitMode.DupPlus => 0x12,
            _ => 0x7F
        };
        Assert.Equal(mode, Icom7100Protocol.DecodeSplitMode(new(0xE0, 0x88, 0x0F, [split])));
        AgentTxMeter meter = new(DateTimeOffset.UnixEpoch, 14_060_000, mode.ToString(), raw, 0, 4, 1, false);
        Assert.Equal(expected, meter.PoPercent);
        Assert.Equal(raw == 0 ? (double?)null : 1, meter.Swr);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(48, 1.5)]
    [InlineData(64, 1.75)]
    [InlineData(80, 2)]
    [InlineData(120, 3)]
    [InlineData(250, 3)]
    public void SwrUsesIcomReferencePoints(int raw, double expected)
    {
        AgentTxMeter meter = new(DateTimeOffset.UnixEpoch, 14_060_000, "Simplex", 143, raw, 1, 1, true);
        Assert.Equal(expected, meter.Swr);
    }

    [Fact]
    public void WrongAddressSettingAndMalformedResponsesAreNotMeterValues()
    {
        Assert.Throws<FormatException>(() => Icom7100Protocol.DecodePowerMeter(new(0x88, 0xE0, 0x15, [0x11, 0, 1])));
        Assert.Throws<FormatException>(() => Icom7100Protocol.DecodePowerMeter(new(0xE0, 0x88, 0x14, [0x0A, 0, 0x13])));
        Assert.Throws<FormatException>(() => Icom7100Protocol.DecodeSwrMeter(new(0xE0, 0x88, 0x15, [0x11, 0, 1])));
        Assert.Throws<FormatException>(() => Icom7100Protocol.DecodePowerMeter(new(0xE0, 0x88, 0x15, [0x11, 0, 0x1A])));
        Assert.Throws<FormatException>(() => Icom7100Protocol.DecodeSwrMeter(new(0xE0, 0x88, 0x15, [0x12, 2, 0x56])));
        Assert.Equal(Icom7100SplitMode.Unknown, Icom7100Protocol.DecodeSplitMode(new(0xE0, 0x88, 0x0F, [])));
    }

    [Fact]
    public void MeterSeparatesNoDataZeroAndOutputAndExpiresWithStation()
    {
        AgentRuntimeState state = new(TimeProvider.System);
        state.UpdateRadio(new("IC-7100", AgentDeviceConnectionState.Connected, 14_060_000, "CW", false, true, null), null);
        state.UpdateTransmission(true, 14_060_000, "CW", null);
        state.RecordTxMeter(new(Icom7100SplitMode.Simplex, null, null, 0, 0));
        AgentTxMeter empty = Assert.IsType<AgentTxMeter>(state.GetSnapshot(null).TxMeter);
        Assert.Null(empty.PoPercent);
        Assert.Null(empty.Swr);
        state.RecordTxMeter(new(Icom7100SplitMode.Simplex, 0, null, 1, 0));
        AgentTxMeter zero = Assert.IsType<AgentTxMeter>(state.GetSnapshot(null).TxMeter);
        Assert.NotEqual(MainWindowViewModel.PresentTxMeter(empty).Values, MainWindowViewModel.PresentTxMeter(zero).Values);
        Assert.True(MainWindowViewModel.PresentTxMeter(zero).Warning);
        state.RecordTxMeter(new(Icom7100SplitMode.Split, 143, 48, 2, 1));
        AgentStatusResponse live = state.GetSnapshot(null);
        Assert.True(live.TxMeter!.IsActive);
        AgentStatusResponse idle = state.UpdateTransmission(false, 7_030_000, "CW", null);
        string json = JsonSerializer.Serialize(idle, JsonSerializerOptions.Web);
        AgentTxMeter last = JsonSerializer.Deserialize<AgentStatusResponse>(json, JsonSerializerOptions.Web)!.TxMeter!;
        Assert.False(last.IsActive);
        Assert.Equal(14_060_000, last.VfoHz);
        Assert.Equal(7_030_000, idle.Radio.FrequencyHz);
        Assert.Equal(50d, last.PoPercent);
        Assert.Equal(1.5, last.Swr);
        TxMeterPresentation presentation = MainWindowViewModel.PresentTxMeter(last);
        Assert.True(presentation.Warning);
        Assert.Contains("SPLIT", presentation.Split, StringComparison.Ordinal);
        Assert.Contains("50%", presentation.Values, StringComparison.Ordinal);
        Assert.False(MainWindowViewModel.PresentTxMeter(last with { SplitMode = "Simplex" }).Warning);
        Assert.Null(state.UpdateTransmission(true, 7_030_000, "CW", null).TxMeter);
        state.RecordTxMeter(new(Icom7100SplitMode.Simplex, 143, null, 1, 0));
        Assert.False(state.RequestStop(null).TxMeter!.IsActive);
        Assert.Null(state.ResetForStationProfile("X6100", null).TxMeter);
    }
}
