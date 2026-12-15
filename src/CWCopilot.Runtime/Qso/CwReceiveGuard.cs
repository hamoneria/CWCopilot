using CWCopilot.Contracts;

namespace CWCopilot.Runtime.Qso;

/// <summary>Один частотный канал и одна незавершённая реплика. Время берётся у источника событий.</summary>
public sealed class CwReceiveGuard(long frequencyHz)
{
    public const string BusyCode = "cw.channel_busy";
    public const string BoundaryCode = "cw.reception_boundary";
    public static readonly TimeSpan FragmentGap = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan ReplyAge = TimeSpan.FromSeconds(90);
    public const double ToneToleranceHz = 45;
    private double? _tone;
    private DateTimeOffset? _previous;
    private bool _canShorten;
    public bool HasEstablishedTone => _canShorten && _tone > 0;

    public void InvalidateShortReplies() => _previous = null;

    public static bool IsBusy(AgentEvent item) =>
        item.Code is BusyCode or "cw.low_confidence" or "cw.message_too_long" ||
        item.CwReception?.Signals.Any(s => s.IsKeyDown) == true ||
        item.Type == AgentEventType.CwDecoded;

    public static bool IsRecent(DateTimeOffset now, DateTimeOffset previous, TimeSpan maximum) =>
        now >= previous && now - previous <= maximum;

    public bool Accept(AgentEvent item, DateTimeOffset after, bool requireFrequency, bool inContact, ref string buffer)
    {
        if (item.Code == BoundaryCode)
        {
            buffer = "";
            _previous = null;
            _canShorten = false;
            return false;
        }
        if (item.Type != AgentEventType.CwDecoded || item.DecodedCw is not { } decoded) return false;
        if (item.TimestampUtc <= after || decoded.Confidence is not (>= 0.65 and <= 1) ||
            string.IsNullOrWhiteSpace(decoded.Text) || !double.IsFinite(decoded.ToneFrequencyHz) ||
            (decoded.RadioFrequencyHz is long source ? source != frequencyHz : requireFrequency))
        {
            buffer = "";
            InvalidateShortReplies();
            return false;
        }
        bool differentTone = _tone is { } tone && decoded.ToneFrequencyHz > 0 &&
            Math.Abs(decoded.ToneFrequencyHz - tone) > ToneToleranceHz;
        if (_previous is null || !IsRecent(item.TimestampUtc, _previous.Value, FragmentGap) || differentTone) buffer = "";
        if (differentTone && inContact)
        {
            InvalidateShortReplies();
            return false;
        }
        _canShorten = decoded.ToneFrequencyHz > 0 && _tone > 0 && !differentTone && _previous is not null;
        _previous = item.TimestampUtc;
        if (decoded.ToneFrequencyHz > 0) _tone = decoded.ToneFrequencyHz;
        return true;
    }
}
