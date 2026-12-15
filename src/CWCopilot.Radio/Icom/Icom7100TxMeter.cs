namespace CWCopilot.Radio.Icom;

public enum Icom7100SplitMode { Unknown, Simplex, Split, DupMinus, DupPlus }

public readonly record struct Icom7100TxReading(
    Icom7100SplitMode SplitMode, int? PeakPo, int? PeakSwr, int PoSamples, int SwrSamples);

// Один экземпляр на весь текст, включая все части и смены скорости ключевания.
internal sealed class Icom7100TxMeter(Icom7100CwController controller, Icom7100SplitMode splitMode,
    Action<Icom7100TxReading> publish)
{
    private int? _po;
    private int? _swr;
    private int _poSamples;
    private int _swrSamples;
    private int _missedPo;
    private int _missedSwr;

    public async Task SampleAsync(CancellationToken token)
    {
        // Не задерживаем дальнейшее наблюдение TX/RX на неподдерживаемой команде.
        if (_missedPo >= 2) return;
        int? power = await controller.ReadMeterAsync(false, token).ConfigureAwait(false);
        if (power is not { } po)
        {
            _missedPo++;
            Publish();
            return;
        }
        _missedPo = 0;
        _poSamples++;
        _po = Math.Max(_po ?? 0, po);
        // В паузах CW нулевой отсчёт КСВ не свидетельствует о согласовании антенны.
        if (po > 0 && _missedSwr < 2)
        {
            int? reading = await controller.ReadMeterAsync(true, token).ConfigureAwait(false);
            if (reading is { } swr)
            {
                _missedSwr = 0;
                _swrSamples++;
                _swr = Math.Max(_swr ?? 0, swr);
            }
            else _missedSwr++;
        }
        Publish();
    }

    private void Publish() => publish(new(splitMode, _po, _swr, _poSamples, _swrSamples));
}
