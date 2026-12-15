using System.Text.RegularExpressions;
using CWCopilot.Domain.Qso;

namespace CWCopilot.Runtime.Ai;

public sealed record FormalQsoCompletion(string RstSent, string RstReceived);

public sealed partial class FormalQsoLifecycle(
    string localCallsign,
    string remoteCallsign)
{
    private readonly string _remoteCallsign =
        CallsignIdentity.NormalizeBase(remoteCallsign);
    private string? _receivedRst;
    private string? _sentRst;
    private bool _receivedClosing;
    private bool _sentClosing;
    private bool _completed;

    public FormalQsoCompletion? ObserveConfirmedExchange(
        string receivedText,
        string transmittedText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(receivedText);
        ArgumentException.ThrowIfNullOrWhiteSpace(transmittedText);
        if (_completed)
        {
            return null;
        }

        string received = Normalize(receivedText);
        string transmitted = Normalize(transmittedText);
        if (!CqMessageParser.MatchesAddresses(transmitted, localCallsign.ToUpperInvariant(), remoteCallsign.ToUpperInvariant())) return null;
        bool receivedAddressed = CqMessageParser.TryGetRemoteStation(received, localCallsign, out string? sender) &&
            sender is not null && CallsignIdentity.NormalizeBase(sender) == _remoteCallsign;
        if (receivedAddressed)
        {
            _receivedRst ??= ExtractRst(received);
            _receivedClosing |= ContainsClosing(received);
        }

        // The Agent confirms this text as the local transmission of the already
        // established session. Operators commonly shorten later turns to
        // "R 5NN" or "TU 73", so repeating both callsigns is not required here.
        _sentRst ??= ExtractRst(transmitted);
        _sentClosing |= ContainsClosing(transmitted);

        if (_receivedRst is null ||
            _sentRst is null ||
            !_receivedClosing ||
            !_sentClosing)
        {
            return null;
        }

        _completed = true;
        return new FormalQsoCompletion(_sentRst, _receivedRst);
    }

    private static string Normalize(string value) =>
        string.Join(
            ' ',
            value.ToUpperInvariant()
                .Split(
                    [' ', '\t', '\r', '\n'],
                    StringSplitOptions.RemoveEmptyEntries));

    private static string? ExtractRst(string value) => CwReport.Parse(value);

    private static bool ContainsClosing(string value) =>
        ClosingRegex().IsMatch(value);

    [GeneratedRegex(@"\b(?:73|SK)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ClosingRegex();
}
