using CWCopilot.Application.Qso;
using CWCopilot.Contracts;
using CWCopilot.Domain.Operators;
using CWCopilot.Domain.Qso;
using CWCopilot.Runtime.Qso;

namespace CWCopilot.UnitTests;

public sealed class CwReleaseGuardTests
{
    [Theory]
    [InlineData("PSE RPT K", "RST 599")]
    [InlineData("QTH? K", "QTH TESTVILLE")]
    [InlineData("CALL? K", "XX0TEST XX0TEST")]
    [InlineData("NR? K", "NO NR")]
    public void ServiceRequestsRequireEstablishedContact(string request, string response)
    {
        OperatorProfile profile = new("XX0TEST", "TESTOP", "TESTVILLE");
        QsoSuggestion previous = new(QsoSuggestionKind.SendExchange, "XX1TEST", "XX1TEST DE XX0TEST RST 599 BK");
        Assert.Null(CwOperatingRequest.Parse(request, profile, previous, false));
        Assert.Null(CwOperatingRequest.Parse("XX0TEST DE XX2TEST " + request, profile, previous, true));
        Assert.Contains(response, CwOperatingRequest.Parse(request, profile, previous, true)!.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void CorrectionsReplaceOnlyAnExplicitlyWithdrawnReport()
    {
        Assert.Equal("579", CwReport.Parse("UR RST 599 HH 579 BK"));
        Assert.Null(CwReport.Parse("RST 599 RST 579 BK"));
        Assert.Null(CwReport.Parse("RST 599 HH BK"));
        Assert.False(CqMessageParser.TryGetRemoteStation("XX0TEST DE XX1TEST XX2TEST K", "XX0TEST", out _));
    }

    [Theory]
    [InlineData("5NN")]
    [InlineData("20M")]
    [InlineData("RST579")]
    [InlineData("XX1?EST")]
    [InlineData("XX1TEST XX2TEST")]
    public void AmbiguousCqDoesNotIdentifyAStation(string candidate)
    {
        Assert.False(CqMessageParser.TryGetCallingStation($"CQ DE {candidate} K", out _));
    }

    [Theory]
    [InlineData("XX1TEST/P")]
    [InlineData("XX/XX1TEST")]
    [InlineData("XX/XX1TEST/QRP")]
    public void PortableCallsRemainIntact(string call)
    {
        Assert.True(CqMessageParser.TryGetCallingStation($"CQ DE {call} K", out string? result));
        Assert.Equal(call, result);
    }

    [Theory]
    [InlineData("UR 5NN 5NN BK", "599")]
    [InlineData("R 579 BK", "579")]
    [InlineData("RST 57N BK", "579")]
    public void ShortTurnsAreLimitedToTheConfirmedContact(string report, string normalized)
    {
        StandardQsoAssistant qso = new(new OperatorProfile("XX0TEST"), requireTurnEnd: true);
        qso.ConfirmSent(qso.ProcessReceived("CQ DE XX1TEST K")!);
        Assert.Null(qso.ProcessReceived(report));
        Assert.Null(qso.ProcessReceived("XX2TEST DE XX1TEST RST 599 BK", true));
        QsoSuggestion exchange = Assert.IsType<QsoSuggestion>(qso.ProcessReceived(report, true));
        Assert.Equal(normalized, qso.ReceivedRst);
        Assert.False(qso.MatchesPendingPurpose("XX2TEST DE XX0TEST RST 599 BK"));
        qso.ConfirmSent(exchange);
        Assert.NotNull(qso.ProcessReceived("TU 73 SK", true));
        Assert.False(qso.MatchesPendingPurpose("XX2TEST DE XX0TEST TU 73 SK"));
    }

    [Theory]
    [InlineData(7_030_000, 700, 1)]
    [InlineData(14_060_000, 900, 1)]
    [InlineData(14_060_000, 700, 60)]
    public void IncompatibleFragmentsAreSeparated(long frequency, double tone, int seconds)
    {
        CwReceiveGuard guard = new(14_060_000);
        DateTimeOffset now = DateTimeOffset.UnixEpoch;
        AgentEvent first = new(1, now.AddTicks(1), AgentEventType.CwDecoded, "RX", 1,
            new("CQ DE", 700, 20, 25, 14_060_000));
        string buffer = "";
        Assert.True(guard.Accept(first, now, true, false, ref buffer));
        buffer = "CQ DE";
        AgentEvent next = new(2, now.AddSeconds(seconds), AgentEventType.CwDecoded, "RX", 2,
            new("XX1TEST K", tone, 20, 25, frequency));
        Assert.Equal(frequency == 14_060_000, guard.Accept(next, now, true, false, ref buffer));
        Assert.Empty(buffer);
    }
}
