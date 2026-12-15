using System.Runtime.ExceptionServices;
using CWCopilot.Domain.Radio;
using CWCopilot.Domain.Telegraphy;
using CWCopilot.Domain.Transmission;
using CWCopilot.Radio.Icom.Civ;

namespace CWCopilot.Radio.Icom;

public sealed class Icom7100CwKeyer : ICwKeyer, IStationCwTransmitter
{
    private static readonly TimeSpan CompletionMargin = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan StatusPollInterval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan CleanupOperationTimeout = TimeSpan.FromSeconds(3);

    private readonly ICivTransport _transport;
    private readonly Icom7100CwController _controller;
    private readonly TimeProvider _timeProvider;
    private readonly bool _leaveTransportOpen;
    private readonly Action? _transmissionStarted;
    private readonly Action<Icom7100TxReading>? _meterUpdated;
    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly object _syncRoot = new();
    private CancellationTokenSource? _activeTransmission;
    private bool _isOpen;
    private bool _isDisposed;

    public Icom7100CwKeyer(ICivTransport transport, TimeProvider timeProvider)
        : this(
            transport,
            timeProvider,
            transportIsAlreadyOpen: false,
            leaveTransportOpen: false,
            transmissionStarted: null)
    {
    }

    public Icom7100CwKeyer(
        ICivTransport transport,
        TimeProvider timeProvider,
        bool transportIsAlreadyOpen,
        bool leaveTransportOpen,
        Action? transmissionStarted = null,
        Action<Icom7100TxReading>? meterUpdated = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _controller = new Icom7100CwController(transport);
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _isOpen = transportIsAlreadyOpen;
        _leaveTransportOpen = leaveTransportOpen;
        _transmissionStarted = transmissionStarted;
        _meterUpdated = meterUpdated;
    }

    public string DisplayName => "Icom IC-7100 CI-V CW keyer";

    public bool IsHardware => true;

    public Icom7100CwState? LastInitialState { get; private set; }

    public Icom7100CwState? LastConfiguredState { get; private set; }

    public Icom7100CwState? LastRestoredState { get; private set; }

    public bool LastRestoreSucceeded { get; private set; }

    public bool LastTransmitObserved { get; private set; }

    public bool LastReceiveConfirmed { get; private set; }

    public int LastMessagePartCount { get; private set; }

    RadioFrequency? IStationCwTransmitter.RestoredFrequency => LastRestoredState?.Frequency;
    RadioMode? IStationCwTransmitter.RestoredMode => LastRestoredState?.Mode.Mode;

    Task IStationCwTransmitter.SendAtAsync(MorseKeyingPlan plan, RadioFrequency frequency,
        int rfPowerLevel, CancellationToken token) => SendTestAsync(plan, new(frequency, rfPowerLevel), token);

    public async Task SendAsync(
        MorseKeyingPlan plan,
        CancellationToken cancellationToken = default) =>
        await SendCoreAsync(plan, testOptions: null, cancellationToken).ConfigureAwait(false);

    public async Task SendTestAsync(
        MorseKeyingPlan plan,
        Icom7100CwTestOptions testOptions,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(testOptions);
        await SendCoreAsync(plan, testOptions, cancellationToken).ConfigureAwait(false);
    }

    private async Task SendCoreAsync(
        MorseKeyingPlan plan,
        Icom7100CwTestOptions? testOptions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.WordsPerMinute is < 6 or > 48)
        {
            throw new ArgumentOutOfRangeException(
                nameof(plan),
                plan.WordsPerMinute,
                "IC-7100 key speed must be 6 to 48 WPM.");
        }

        IReadOnlyList<CwTransmissionSegment> transmissionSegments = plan.EffectiveSegments;
        List<(CwTransmissionSegment Segment, List<string> Parts)> preparedSegments =
            transmissionSegments
                .Select(static segment => (segment, SplitMessage(segment.Text)))
                .ToList();
        await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        LastInitialState = null;
        LastConfiguredState = null;
        LastRestoredState = null;
        LastRestoreSucceeded = false;
        LastTransmitObserved = false;
        LastReceiveConfirmed = false;
        LastMessagePartCount = preparedSegments.Sum(static segment => segment.Parts.Count);
        CancellationTokenSource? transmission = null;
        Exception? operationFailure = null;
        Exception? cleanupFailure = null;
        Icom7100CwState? initial = null;
        try
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            if (!_isOpen)
            {
                await _transport.OpenAsync(cancellationToken).ConfigureAwait(false);
                _isOpen = true;
            }

            transmission = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (_syncRoot)
            {
                _activeTransmission = transmission;
            }

            initial = await _controller.ReadStateAsync(transmission.Token).ConfigureAwait(false);
            LastInitialState = initial;
            if (testOptions is not null)
            {
                await _controller.SetFrequencyAsync(testOptions.Frequency, transmission.Token)
                    .ConfigureAwait(false);
                await _controller.SetRfPowerLevelAsync(testOptions.RfPowerLevel, transmission.Token)
                    .ConfigureAwait(false);
            }

            await _controller.SetModeAsync(
                    Icom7100Protocol.EncodeMode(RadioMode.Cw),
                    filter: 1,
                    transmission.Token)
                .ConfigureAwait(false);
            await _controller.SetBreakInModeAsync(Icom7100BreakInMode.Semi, transmission.Token)
                .ConfigureAwait(false);
            await _controller.SetKeySpeedAsync(plan.WordsPerMinute, transmission.Token)
                .ConfigureAwait(false);
            Icom7100CwState configured = await _controller.ReadStateAsync(transmission.Token)
                .ConfigureAwait(false);
            EnsureConfigured(configured, initial, plan.WordsPerMinute, testOptions);
            LastConfiguredState = configured;
            Icom7100TxMeter? meter = null;
            if (_meterUpdated is not null)
            {
                Icom7100SplitMode split = await _controller.ReadSplitModeAsync(transmission.Token).ConfigureAwait(false);
                meter = new(_controller, split, _meterUpdated);
            }
            int configuredWordsPerMinute = plan.WordsPerMinute;
            foreach ((CwTransmissionSegment segment, List<string> messageParts) in
                preparedSegments)
            {
                if (segment.WordsPerMinute != configuredWordsPerMinute)
                {
                    await _controller.SetKeySpeedAsync(
                            segment.WordsPerMinute,
                            transmission.Token)
                        .ConfigureAwait(false);
                    configuredWordsPerMinute = segment.WordsPerMinute;
                }

                for (int partIndex = 0; partIndex < messageParts.Count; partIndex++)
                {
                    string messagePart = messageParts[partIndex];
                    if (partIndex > 0)
                    {
                        // CAT разбивает текст на буферы; между ними сохраняется граница слов.
                        await Task.Delay(TimeSpan.FromMilliseconds(8400d / segment.WordsPerMinute),
                            _timeProvider, transmission.Token).ConfigureAwait(false);
                    }
                    LastReceiveConfirmed = false;
                    await _controller.SendMessageAsync(messagePart, transmission.Token)
                        .ConfigureAwait(false);
                    MorseKeyingPlan partPlan = MorseKeyingEncoder.Encode(
                        messagePart,
                        segment.WordsPerMinute);
                    await ObserveTransmissionAsync(partPlan, meter, transmission.Token)
                        .ConfigureAwait(false);
                }

                if (segment.PauseAfter > TimeSpan.Zero)
                {
                    await Task.Delay(segment.PauseAfter, _timeProvider, transmission.Token)
                        .ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }

        if (initial is not null)
        {
            List<Exception> cleanupErrors = [];
            if (operationFailure is OperationCanceledException or TimeoutException or IOException)
            {
                await CaptureCleanupErrorAsync(
                        token => _transport.RecoverAsync(token).AsTask(),
                        cleanupErrors)
                    .ConfigureAwait(false);
            }
            await CaptureCleanupErrorAsync(
                    token => _controller.StopAsync(token),
                    cleanupErrors)
                .ConfigureAwait(false);
            if (!LastReceiveConfirmed)
            {
                bool receiveConfirmed = false;
                await CaptureCleanupErrorAsync(
                        async token =>
                        {
                            receiveConfirmed = !await _controller
                                .ReadIsTransmittingAsync(token)
                                .ConfigureAwait(false);
                            if (!receiveConfirmed)
                                throw new InvalidOperationException(
                                    "IC-7100 still reports TX after the emergency CW stop command.");
                        },
                        cleanupErrors)
                    .ConfigureAwait(false);
                LastReceiveConfirmed = receiveConfirmed;
            }
            if (LastReceiveConfirmed)
            {
                // Восстанавливаем параметры только после подтверждения выключенного передатчика.
                await CaptureCleanupErrorAsync(
                    token => _controller.SetKeySpeedLevelAsync(
                        initial.KeySpeedLevel,
                        token),
                    cleanupErrors)
                .ConfigureAwait(false);
                await CaptureCleanupErrorAsync(
                        token => _controller.SetBreakInModeAsync(
                            initial.BreakInMode,
                            token),
                        cleanupErrors)
                    .ConfigureAwait(false);
                await CaptureCleanupErrorAsync(
                        token => _controller.SetModeAsync(
                            initial.Mode.ModeCode,
                            initial.Mode.Filter,
                            token),
                        cleanupErrors)
                    .ConfigureAwait(false);
                if (testOptions is not null)
                {
                    await CaptureCleanupErrorAsync(
                            token => _controller.SetRfPowerLevelAsync(
                                initial.RfPowerLevel,
                                token),
                            cleanupErrors)
                        .ConfigureAwait(false);
                    await CaptureCleanupErrorAsync(
                            token => _controller.SetFrequencyAsync(
                                initial.Frequency,
                                token),
                            cleanupErrors)
                        .ConfigureAwait(false);
                }

                Icom7100CwState? restored = null;
                await CaptureCleanupErrorAsync(
                        async token =>
                        {
                            restored = await _controller.ReadStateAsync(token)
                                .ConfigureAwait(false);
                        },
                        cleanupErrors)
                    .ConfigureAwait(false);
                if (restored is not null && restored != initial)
                {
                    cleanupErrors.Add(new InvalidOperationException(
                        "IC-7100 state verification did not match the initial state."));
                }

                LastRestoredState = restored;
                LastRestoreSucceeded = LastReceiveConfirmed && restored == initial && cleanupErrors.Count == 0;
            }

            if (cleanupErrors.Count > 0)
            {
                cleanupFailure = new AggregateException(
                    "One or more IC-7100 cleanup operations failed.",
                    cleanupErrors);
            }
        }

        lock (_syncRoot)
        {
            if (ReferenceEquals(_activeTransmission, transmission))
            {
                _activeTransmission = null;
            }
        }

        transmission?.Dispose();
        _sendGate.Release();
        if (operationFailure is not null)
        {
            ExceptionDispatchInfo.Capture(operationFailure).Throw();
        }

        if (cleanupFailure is not null)
        {
            throw new InvalidOperationException(
                "IC-7100 CW transmission completed, but radio state restoration failed.",
                cleanupFailure);
        }
    }

    private async Task ObserveTransmissionAsync(
        MorseKeyingPlan plan,
        Icom7100TxMeter? meter,
        CancellationToken cancellationToken)
    {
        DateTimeOffset deadline = _timeProvider.GetUtcNow() +
            plan.TotalDuration +
            CompletionMargin;
        bool partTransmitObserved = false;
        while (_timeProvider.GetUtcNow() <= deadline)
        {
            long pollStart = _timeProvider.GetTimestamp();
            bool isTransmitting = await _controller
                .ReadIsTransmittingAsync(cancellationToken)
                .ConfigureAwait(false);
            if (isTransmitting)
            {
                partTransmitObserved = true;
                if (!LastTransmitObserved)
                {
                    LastTransmitObserved = true;
                    _transmissionStarted?.Invoke();
                }
                if (meter is not null)
                    await meter.SampleAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (partTransmitObserved)
            {
                LastReceiveConfirmed = true;
                return;
            }

            TimeSpan delay = meter is null ? StatusPollInterval : StatusPollInterval - _timeProvider.GetElapsedTime(pollStart);
            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }

        if (!partTransmitObserved)
        {
            throw new InvalidOperationException(
                "IC-7100 did not confirm physical TX through CI-V status read-back.");
        }

        throw new TimeoutException(
            "IC-7100 did not return to RX before the CW transmission deadline.");
    }

    private static List<string> SplitMessage(string text)
    {
        const int maximumPartLength = 30;
        string[] words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        List<string> parts = [];
        System.Text.StringBuilder current = new(maximumPartLength);
        foreach (string word in words)
        {
            if (word.Length > maximumPartLength)
            {
                throw new ArgumentException(
                    "A single CW word cannot exceed the IC-7100 30 character buffer.",
                    nameof(text));
            }

            int requiredLength = current.Length == 0
                ? word.Length
                : current.Length + 1 + word.Length;
            if (requiredLength > maximumPartLength)
            {
                parts.Add(current.ToString());
                current.Clear();
            }

            if (current.Length > 0)
            {
                current.Append(' ');
            }

            current.Append(word);
        }

        if (current.Length > 0)
        {
            parts.Add(current.ToString());
        }

        return parts;
    }

    private static async Task CaptureCleanupErrorAsync(
        Func<CancellationToken, Task> operation,
        List<Exception> errors)
    {
        try
        {
            using CancellationTokenSource deadline = new(CleanupOperationTimeout);
            await operation(deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            errors.Add(exception);
        }
    }

    private static void EnsureConfigured(
        Icom7100CwState configured,
        Icom7100CwState initial,
        int wordsPerMinute,
        Icom7100CwTestOptions? testOptions)
    {
        RadioFrequency expectedFrequency = testOptions?.Frequency ?? initial.Frequency;
        int expectedPower = testOptions?.RfPowerLevel ?? initial.RfPowerLevel;
        int expectedKeySpeed = Icom7100Protocol.EncodeKeySpeedLevel(wordsPerMinute);
        if (configured.Frequency != expectedFrequency ||
            configured.Mode.ModeCode != Icom7100Protocol.EncodeMode(RadioMode.Cw) ||
            configured.Mode.Filter != 1 ||
            configured.BreakInMode != Icom7100BreakInMode.Semi ||
            configured.KeySpeedLevel != expectedKeySpeed ||
            configured.RfPowerLevel != expectedPower)
        {
            throw new InvalidOperationException(
                "IC-7100 read-back does not match the requested CW transmit configuration.");
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CancellationTokenSource? active;
        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_isDisposed, this);
            active = _activeTransmission;
            active?.Cancel();
        }

        bool entered = await _sendGate
            .WaitAsync(CleanupOperationTimeout, cancellationToken)
            .ConfigureAwait(false);
        if (!entered)
        {
            using CancellationTokenSource recovery = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            recovery.CancelAfter(CleanupOperationTimeout);
            await _transport.RecoverAsync(recovery.Token).AsTask().WaitAsync(recovery.Token).ConfigureAwait(false);
            entered = await _sendGate
                .WaitAsync(CleanupOperationTimeout, cancellationToken)
                .ConfigureAwait(false);
        }
        if (!entered)
            throw new TimeoutException("The active IC-7100 CW operation did not yield to STOP.");

        try
        {
            if (active is not null && LastReceiveConfirmed) return;
            LastReceiveConfirmed = false;
            using CancellationTokenSource stopDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            stopDeadline.CancelAfter(CleanupOperationTimeout);
            await _controller.StopAsync(stopDeadline.Token)
                .WaitAsync(stopDeadline.Token)
                .ConfigureAwait(false);
            using CancellationTokenSource readDeadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readDeadline.CancelAfter(CleanupOperationTimeout);
            LastReceiveConfirmed = !await _controller
                .ReadIsTransmittingAsync(readDeadline.Token)
                .WaitAsync(readDeadline.Token)
                .ConfigureAwait(false);
            if (!LastReceiveConfirmed)
                throw new InvalidOperationException(
                    "IC-7100 still reports TX after the emergency CW stop command.");
        }
        finally
        {
            _sendGate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_syncRoot)
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            _activeTransmission?.Cancel();
        }

        await _sendGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!_leaveTransportOpen)
            {
                await _transport.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _sendGate.Release();
            _sendGate.Dispose();
        }
    }
}
