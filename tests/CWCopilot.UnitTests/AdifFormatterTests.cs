using CWCopilot.Domain.Qso;
using CWCopilot.Domain.Radio;
using CWCopilot.Storage.Adif;
using CWCopilot.Storage.Updates;

namespace CWCopilot.UnitTests;

public sealed class AdifFormatterTests
{
    [Fact]
    public void NewLogHeaderIdentifiesTheRunningBuild()
    {
        string version = ProductBuild.Current.Version;
        Assert.Contains($"<PROGRAMVERSION:{version.Length}>{version}<EOH>", AdifFormatter.FormatHeader(DateTimeOffset.UnixEpoch));
    }

    [Fact]
    public void FormatRecordWritesRequiredCwFieldsUsingUtc()
    {
        QsoLogEntry entry = new(
            new DateTimeOffset(2026, 2, 3, 14, 5, 6, TimeSpan.FromHours(3)),
            "xx1test/p",
            new RadioFrequency(14_060_000),
            "599",
            "579");

        string record = AdifFormatter.FormatRecord(entry, "XX0TEST");

        Assert.Equal(
            "<QSO_DATE:8>20260203<TIME_ON:6>110506<CALL:9>XX1TEST/P" +
            "<FREQ:5>14.06<MODE:2>CW<RST_SENT:3>599<RST_RCVD:3>579" +
            "<STATION_CALLSIGN:7>XX0TEST<EOR>",
            record);
    }

    [Fact]
    public void FormatHeaderUsesAdif317AndNoLeadingLengthZeros()
    {
        DateTimeOffset createdAt = new(2026, 2, 3, 11, 5, 6, TimeSpan.Zero);

        string header = AdifFormatter.FormatHeader(createdAt, "0.1.0");

        Assert.Equal(
            "<ADIF_VER:5>3.1.7<CREATED_TIMESTAMP:15>20260203 110506" +
            "<PROGRAMID:9>CWCopilot<PROGRAMVERSION:5>0.1.0<EOH>",
            header);
    }

    [Fact]
    public void FormatRecordRejectsNonAsciiStationCallsign()
    {
        QsoLogEntry entry = new(
            DateTimeOffset.UnixEpoch,
            "XX1TEST",
            new RadioFrequency(7_030_000));

        Assert.Throws<ArgumentException>(() =>
            AdifFormatter.FormatRecord(entry, "ТЕСТ"));
    }
}
