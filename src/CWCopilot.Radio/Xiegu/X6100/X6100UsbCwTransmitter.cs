using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Domain.Transmission;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Xiegu.X6100;

public sealed class X6100UsbCwTransmitter(ICivTransport transport, ICwAudioOutput audioOutput,
    string endpointId, int levelPercent, Action transmissionStarted) : IStationCwTransmitter
{
    private readonly X6100AudioTransmitController _cat = new(transport);
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly Lock _sync = new();
    private CancellationTokenSource? _active;
    private bool _disposed;
    public bool LastReceiveConfirmed { get; private set; }
    public bool LastRestoreSucceeded { get; private set; }
    public int LastMessagePartCount { get; private set; }
    public RadioFrequency? RestoredFrequency { get; private set; }
    public RadioMode? RestoredMode { get; private set; }

    public async Task SendAtAsync(MorseKeyingPlan plan, RadioFrequency frequency, int rfPowerLevel, CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _send.WaitAsync(token).ConfigureAwait(false);
        using CancellationTokenSource send = CancellationTokenSource.CreateLinkedTokenSource(token);
        X6100AudioTransmitState? initial = null;
        IPreparedCwAudio? prepared = null;
        bool pttRequested = false;
        bool settingsChanged = false;
        try
        {
            lock (_sync) _active = send;
            LastReceiveConfirmed = false;
            LastRestoreSucceeded = false;
            LastMessagePartCount = 0;
            RestoredFrequency = null;
            RestoredMode = null;
            if (await _cat.ReadIsTransmittingAsync(send.Token).ConfigureAwait(false))
                throw new InvalidOperationException("X6100 уже передаёт. Проверьте PTT.");
            initial = await _cat.ReadStateAsync(send.Token).ConfigureAwait(false);
            prepared = audioOutput.Prepare(endpointId, plan, X6100AudioTransmitController.ToneFrequencyHz, levelPercent);
            send.Token.ThrowIfCancellationRequested();
            settingsChanged = true;
            await _cat.ConfigureAsync(frequency, rfPowerLevel, send.Token).ConfigureAwait(false);
            send.Token.ThrowIfCancellationRequested();
            pttRequested = true;
            await _cat.SetTransmitAsync(true, send.Token).ConfigureAwait(false);
            await _cat.VerifyTransmitFrequencyAsync(frequency, send.Token).ConfigureAwait(false);
            transmissionStarted();
            send.CancelAfter(plan.TotalDuration + TimeSpan.FromSeconds(3));
            await PlayWhileTransmittingAsync(prepared, send.Token).ConfigureAwait(false);
            LastMessagePartCount = 1;
        }
        finally
        {
            try
            {
                // Даже потерянный ACK включения PTT требует команды отключения.
                // Сначала снимаем PTT. Закрытие аудиодрайвера может занять время.
                await ConfirmEndOfTransmissionAsync(pttRequested).ConfigureAwait(false);
                if (settingsChanged && initial is not null)
                {
                    using CancellationTokenSource restore = new(TimeSpan.FromSeconds(6));
                    await _cat.RestoreAsync(initial, restore.Token).WaitAsync(restore.Token).ConfigureAwait(false);
                }
                LastRestoreSucceeded = true;
                RestoredFrequency = initial?.Receive.Frequency;
                RestoredMode = initial?.Receive.Mode;
            }
            finally
            {
                try { prepared?.Dispose(); }
                finally
                {
                    lock (_sync) _active = null;
                    _send.Release();
                }
            }
        }
    }

    private async Task ConfirmEndOfTransmissionAsync(bool pttRequested)
    {
        using CancellationTokenSource off = new(TimeSpan.FromSeconds(4));
        if (pttRequested)
            await _cat.SetTransmitAsync(false, off.Token).WaitAsync(off.Token).ConfigureAwait(false);
        LastReceiveConfirmed = !await _cat.ReadIsTransmittingAsync(off.Token).WaitAsync(off.Token).ConfigureAwait(false);
        if (!LastReceiveConfirmed)
            throw new InvalidOperationException("CAT не подтвердил возврат X6100 в приём.");
    }

    private async Task PlayWhileTransmittingAsync(IPreparedCwAudio prepared, CancellationToken token)
    {
        using CancellationTokenSource playback = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task playing = prepared.PlayAsync(playback.Token);
        try
        {
            while (!playing.IsCompleted)
            {
                await Task.WhenAny(playing, Task.Delay(250, token)).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (!playing.IsCompleted && !await _cat.ReadIsTransmittingAsync(token).ConfigureAwait(false))
                    throw new IOException("X6100 вернулся в приём до окончания сообщения.");
            }
            await playing.ConfigureAwait(false);
            if (!await _cat.ReadIsTransmittingAsync(token).ConfigureAwait(false))
                throw new IOException("Передача прервалась до подтверждения окончания USB-CW.");
        }
        finally { await playback.CancelAsync().ConfigureAwait(false); }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _active?.Cancel();
        }
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(6));
        if (!await _send.WaitAsync(TimeSpan.FromMilliseconds(400), deadline.Token).ConfigureAwait(false))
        {
            await transport.RecoverAsync(deadline.Token).AsTask().WaitAsync(deadline.Token).ConfigureAwait(false);
            // STOP должен снять PTT, даже если драйвер воспроизведения ещё закрывается.
            await ReleasePttAsync(deadline.Token).ConfigureAwait(false);
            return;
        }
        try { await ReleasePttAsync(deadline.Token).ConfigureAwait(false); }
        finally { _send.Release(); }
    }

    private async Task ReleasePttAsync(CancellationToken token)
    {
        LastReceiveConfirmed = false;
        await _cat.SetTransmitAsync(false, token).WaitAsync(token).ConfigureAwait(false);
        LastReceiveConfirmed = !await _cat.ReadIsTransmittingAsync(token).WaitAsync(token).ConfigureAwait(false);
        if (!LastReceiveConfirmed) throw new InvalidOperationException("X6100 всё ещё сообщает TX после STOP.");
    }

    public async ValueTask DisposeAsync()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _active?.Cancel();
        }
        await _send.WaitAsync().ConfigureAwait(false);
        _send.Release();
        _send.Dispose();
    }
}
