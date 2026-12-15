using System.IO.Ports;

namespace CWCopilot.Radio.Icom.Civ;

public sealed class SerialCivTransport : ICivTransport
{
    private readonly SerialCivTransportOptions _options;
    private readonly ICivTrafficSink _trafficSink;
    private readonly SemaphoreSlim _exchangeGate = new(1, 1);
    private readonly object _portSync = new();
    private static readonly TimeSpan LifecycleTimeout = TimeSpan.FromSeconds(3);
    private SerialPort? _serialPort;
    private bool _isDisposed;
    private bool _opening;
    private long _connectionGeneration;

    public SerialCivTransport(
        SerialCivTransportOptions options,
        ICivTrafficSink trafficSink)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(trafficSink);
        _options = options;
        _trafficSink = trafficSink;
    }

    public async ValueTask OpenAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_isDisposed, this);

        long generation;
        lock (_portSync)
        {
            if (_serialPort is not null || _opening)
                throw new InvalidOperationException("CI-V transport is already open.");
            _opening = true;
            generation = ++_connectionGeneration;
        }

        SerialPort port = new(
            _options.PortName,
            _options.BaudRate,
            Parity.None,
            dataBits: 8,
            StopBits.One)
        {
            Handshake = Handshake.None,
            DtrEnable = false,
            RtsEnable = false,
            ReadTimeout = Timeout.Infinite,
            WriteTimeout = 2_000
        };

        Task open = Task.Run(() =>
        {
            port.Open();
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
        }, CancellationToken.None);
        try
        {
            await open.WaitAsync(LifecycleTimeout, cancellationToken).ConfigureAwait(false);
            lock (_portSync)
            {
                ObjectDisposedException.ThrowIf(_isDisposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                if (generation != _connectionGeneration)
                    throw new IOException("The serial connection was superseded by recovery.");
                _serialPort = port;
            }
        }
        catch
        {
            // Драйвер может игнорировать отмену. Позднее открытие никогда не становится активным.
            _ = CloseAfterOpenAsync(open, port);
            throw;
        }
        finally
        {
            lock (_portSync)
                if (generation == _connectionGeneration) _opening = false;
        }
    }

    public async Task<CivFrame> ExchangeAsync(
        CivFrame request,
        Func<CivFrame, bool> responsePredicate,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        await ExchangeCoreAsync(request, responsePredicate, timeout, false, cancellationToken).ConfigureAwait(false)
            ?? throw new TimeoutException("CI-V response timeout.");

    public Task<CivFrame?> TryReadIndicatorAsync(CivFrame request, Func<CivFrame, bool> responsePredicate,
        TimeSpan timeout, CancellationToken cancellationToken) =>
        ExchangeCoreAsync(request, responsePredicate, timeout, true, cancellationToken);

    private async Task<CivFrame?> ExchangeCoreAsync(CivFrame request, Func<CivFrame, bool> responsePredicate,
        TimeSpan timeout, bool optional, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(responsePredicate);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        await _exchangeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            SerialPort port;
            lock (_portSync)
                port = _serialPort ?? throw new InvalidOperationException("CI-V transport is not open.");
            byte[] requestBytes = CivFrameCodec.Encode(request);
            CivFrameStreamDecoder decoder = new();
            _trafficSink.Record(CivTrafficDirection.CatOut, requestBytes);
            using CancellationTokenSource timeoutSource = new(timeout);
            using CancellationTokenSource linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                timeoutSource.Token);
            bool waitingForInput = false;
            try
            {
                await port.BaseStream.WriteAsync(requestBytes, linkedSource.Token)
                    .AsTask().WaitAsync(linkedSource.Token).ConfigureAwait(false);
                await port.BaseStream.FlushAsync(linkedSource.Token)
                    .WaitAsync(linkedSource.Token).ConfigureAwait(false);

                byte[] readBuffer = new byte[128];
                while (true)
                {
                    // Для необязательного опроса не оставляем в драйвере незавершённое чтение.
                    // При обрыве обычного обмена по-прежнему прерываем ввод-вывод через AbortPortAsync.
                    if (optional)
                    {
                        waitingForInput = true;
                        while (port.BytesToRead == 0)
                            await Task.Delay(4, linkedSource.Token).ConfigureAwait(false);
                        waitingForInput = false;
                    }
                    Task<int> read = port.BaseStream.ReadAsync(readBuffer, linkedSource.Token).AsTask();
                    int bytesRead = await read.WaitAsync(linkedSource.Token).ConfigureAwait(false);

                    if (bytesRead == 0)
                        throw new EndOfStreamException("Serial CI-V stream was closed.");

                    ReadOnlySpan<byte> received = readBuffer.AsSpan(0, bytesRead);
                    _trafficSink.Record(CivTrafficDirection.CatIn, received);

                    foreach (CivFrame frame in decoder.Push(received))
                    {
                        if (responsePredicate(frame)) return frame;
                    }
                }
            }
            catch (OperationCanceledException) when (waitingForInput)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            catch (OperationCanceledException)
            {
                await AbortPortAsync(port, CancellationToken.None).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) throw;
                if (optional) throw new IOException("CI-V indicator I/O failed.");
                throw new TimeoutException(
                    $"No matching CI-V response within {timeout.TotalMilliseconds:0} ms.");
            }
        }
        finally
        {
            _exchangeGate.Release();
        }
    }

    public async ValueTask RecoverAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_isDisposed, this);
        SerialPort? current;
        lock (_portSync)
        {
            current = _serialPort;
            _connectionGeneration++;
            _opening = false;
        }
        if (current is not null) await AbortPortAsync(current, cancellationToken).ConfigureAwait(false);
        await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        await OpenAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task AbortPortAsync(SerialPort port, CancellationToken cancellationToken)
    {
        lock (_portSync)
            if (ReferenceEquals(_serialPort, port)) _serialPort = null;
        await Task.Run(port.Dispose, CancellationToken.None)
            .WaitAsync(LifecycleTimeout, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CloseAfterOpenAsync(Task open, SerialPort port)
    {
        try { await open.ConfigureAwait(false); }
        catch (Exception) { }
        try { await Task.Run(port.Dispose, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { }
    }

    public async ValueTask DisposeAsync()
    {
        SerialPort? port;
        lock (_portSync)
        {
            if (_isDisposed) return;
            _isDisposed = true;
            _connectionGeneration++;
            _opening = false;
            port = _serialPort;
            _serialPort = null;
        }
        if (port is not null) await AbortPortAsync(port, CancellationToken.None).ConfigureAwait(false);
        // Gate не уничтожаем, пока старый драйверный read может завершиться и освободить его.
    }
}
