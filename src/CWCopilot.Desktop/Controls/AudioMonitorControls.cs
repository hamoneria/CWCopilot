using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using CWCopilot.Agent.Client;
using CWCopilot.Audio.Diagnostics;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;
using Microsoft.Win32;
using NAudio;

namespace CWCopilot.Desktop.Controls;

public sealed class AudioMonitorControls : UserControl, IDisposable, IAsyncDisposable
{
    private readonly Button _sound = new();
    private readonly Button _record = new();
    private readonly Slider _volume = new() { Minimum = 0, Maximum = 1, Value = 0.5, Width = 75, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _volumeValue = new()
    {
        Text = "50%",
        MinWidth = 30,
        FontSize = 11,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(4, 0, 0, 0)
    };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 11, Margin = new Thickness(0, 7, 0, 0) };
    private IAgentAudioStreamClient? _client;
    private CancellationTokenSource? _streamCancellation;
    private Task? _streamTask;
    private LivePcmPlayback? _playback;
    private PcmWaveRecorder? _recorder;
    private string _directory = Path.Combine(CWCopilotDataPaths.Resolve(AppContext.BaseDirectory).UserRoot, "recordings");
    private bool _soundEnabled;
    private bool _receiving;
    private bool _disposed;
    private long _lastSequence;
    private DateTimeOffset? _lastTimestamp;
    private int _packetCount;
    private long _lostPackets;
    private DateTimeOffset _lastFrameReceived;
    private readonly DispatcherTimer _freshnessTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public AudioMonitorControls()
    {
        StackPanel panel = new();
        WrapPanel buttons = new();
        _sound.Content = UiText.Get("AudioListen");
        _sound.Margin = new Thickness(0, 0, 6, 4);
        _record.Content = UiText.Get("AudioRecord");
        _record.Margin = new Thickness(0, 0, 6, 4);
        _volume.ToolTip = UiText.Get("AudioVolume");
        AutomationProperties.SetName(_volume, UiText.Get("AudioVolume"));
        _volume.SmallChange = 0.05;
        _volume.LargeChange = 0.1;
        _volume.IsMoveToPointEnabled = true;
        StackPanel volumePanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        volumePanel.Children.Add(_volume); volumePanel.Children.Add(_volumeValue);
        buttons.Children.Add(_sound); buttons.Children.Add(volumePanel);
        WrapPanel recording = new() { Margin = new Thickness(0, 6, 0, 0) };
        recording.Children.Add(_record);
        Button review = new() { Content = UiText.Get("AudioOpenRecording"), Margin = new Thickness(0, 0, 0, 4) };
        recording.Children.Add(review);
        panel.Children.Add(buttons); panel.Children.Add(recording); panel.Children.Add(_status);
        Content = panel;
        _sound.Click += async (_, _) =>
        {
            _soundEnabled = !_soundEnabled;
            if (!_soundEnabled) ClosePlayback();
            UpdateButtons();
            if (_soundEnabled) StartStreaming();
            else if (_recorder is null) await StopStreamingAsync().ConfigureAwait(true);
        };
        _volume.ValueChanged += (_, _) =>
        {
            _volumeValue.Text = $"{_volume.Value * 100:0}%";
            if (_playback is not null) _playback.Volume = (float)_volume.Value;
        };
        _record.Click += async (_, _) =>
        {
            if (_recorder is not null)
            {
                if (CloseRecording()) _status.Text = UiText.Get("AudioRecordingSaved");
                if (!_soundEnabled) await StopStreamingAsync().ConfigureAwait(true);
                UpdateButtons();
                return;
            }
            try
            {
                Directory.CreateDirectory(_directory);
                SaveFileDialog dialog = new()
                {
                    Filter = UiText.Get("AudioFileType"),
                    DefaultExt = ".wav",
                    AddExtension = true,
                    InitialDirectory = _directory,
                    FileName = $"CW-{DateTime.Now:yyyyMMdd-HHmmss}.wav"
                };
                if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
                _recorder = new PcmWaveRecorder(dialog.FileName);
                UpdateButtons(); StartStreaming();
            }
            catch (Exception exception) when (IsAudioError(exception)) { ReportFailure(); }
        };
        review.Click += (_, _) =>
        {
            OpenFileDialog dialog = new() { Filter = UiText.Get("AudioFileType"), InitialDirectory = Directory.Exists(_directory) ? _directory : null };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            new AudioReviewWindow(dialog.FileName) { Owner = Window.GetWindow(this) }.Show();
        };
        Unloaded += async (_, _) => await DisposeAsync().ConfigureAwait(true);
        _freshnessTimer.Tick += (_, _) =>
        {
            if (_receiving && DateTimeOffset.UtcNow - _lastFrameReceived > TimeSpan.FromSeconds(2))
            {
                ClosePlayback();
                _status.Text = UiText.Get("AudioNoFreshData");
            }
        };
        UpdateButtons();
    }

    public void Configure(IAgentApiClient client, string? recordingDirectory = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _client = client as IAgentAudioStreamClient;
        if (recordingDirectory is not null) _directory = recordingDirectory;
        UpdateButtons();
    }

    public void SetReceiveState(bool receiving)
    {
        _receiving = receiving;
        if (!receiving)
        {
            ClosePlayback();
            _status.Text = UiText.Get("AudioWaitingForReceive");
        }
        else if (_streamTask is not { IsCompleted: false }) _status.Text = UiText.Get("AudioSoundOff");
    }

    public Task StopAsync() => StopStreamingAsync();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _freshnessTimer.Stop();
        _streamCancellation?.Cancel();
        ClosePlayback();
        CloseRecording();
        _streamCancellation?.Dispose();
        _streamCancellation = null;
        _soundEnabled = false;
        UpdateButtons();
        GC.SuppressFinalize(this);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        try { await StopStreamingAsync().ConfigureAwait(true); }
        finally { Dispose(); }
    }

    private void StartStreaming()
    {
        if (_disposed || _client is null || _streamTask is { IsCompleted: false }) return;
        _streamCancellation?.Dispose();
        _streamCancellation = new();
        _lastSequence = 0; _lastTimestamp = null; _packetCount = 0; _lostPackets = 0;
        _lastFrameReceived = DateTimeOffset.UtcNow;
        _freshnessTimer.Start();
        _status.Text = UiText.Get(_receiving ? "AudioConnecting" : "AudioWaitingForReceive");
        _streamTask = ReadStreamAsync(_streamCancellation.Token);
    }

    private async Task ReadStreamAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (AgentAudioPcmFrame frame in _client!.WatchAudioAsync(cancellationToken).ConfigureAwait(true))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Состояние RX приходит отдельно от PCM: уже доставленный пакет не должен снова включать звук после STOP.
                if (!_receiving)
                {
                    _lastSequence = frame.Sequence;
                    continue;
                }
                if (_lastSequence > 0 && frame.Sequence <= _lastSequence) continue;
                bool gap = frame.Discontinuity || (_lastSequence != 0 && frame.Sequence != _lastSequence + 1);
                if (_lastSequence > 0 && frame.Sequence > _lastSequence + 1) _lostPackets += frame.Sequence - _lastSequence - 1;
                _lastFrameReceived = DateTimeOffset.UtcNow;
                _lastSequence = frame.Sequence;
                if (_soundEnabled)
                {
                    _playback ??= new LivePcmPlayback();
                    _playback.Volume = (float)_volume.Value;
                    _playback.Push(frame.Pcm16, gap);
                }
                if (_recorder is not null)
                {
                    double duration = frame.Pcm16.Length / (frame.SampleRate * 2d);
                    if (_lastTimestamp is DateTimeOffset last)
                    {
                        double missing = (frame.TimestampUtc - last).TotalSeconds - duration;
                        if (missing > 0.15) _recorder.AppendSilence(TimeSpan.FromSeconds(missing));
                    }
                    _recorder.Append(frame.Pcm16);
                    if (++_packetCount % 10 == 0) _recorder.Flush();
                }
                _lastTimestamp = frame.TimestampUtc;
                _status.Text = _recorder is not null
                    ? UiText.Format("AudioRecordingTime", _recorder.Duration.ToString(@"hh\:mm\:ss", System.Globalization.CultureInfo.InvariantCulture))
                    : UiText.Format("AudioLiveBuffer", _playback?.BufferedMilliseconds ?? 0);
                if (_lostPackets > 0) _status.Text += " · " + UiText.Format("AudioGaps", _lostPackets);
            }
            if (!cancellationToken.IsCancellationRequested) _status.Text = UiText.Get("AudioStreamEnded");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (HttpRequestException exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        { _status.Text = UiText.Get("AudioServerUpdateNeeded"); }
        catch (Exception exception) when (IsAudioError(exception)) { ReportFailure(); }
        finally
        {
            _freshnessTimer.Stop();
            ClosePlayback();
            CloseRecording();
            _soundEnabled = false;
            UpdateButtons();
        }
    }

    private async Task StopStreamingAsync()
    {
        _streamCancellation?.Cancel();
        if (_streamTask is not null) await _streamTask.ConfigureAwait(true);
        _streamTask = null;
        _streamCancellation?.Dispose(); _streamCancellation = null;
        ClosePlayback();
        CloseRecording();
        _soundEnabled = false;
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        _sound.IsEnabled = !_disposed && _client is not null;
        _record.IsEnabled = !_disposed && _client is not null;
        _sound.Content = UiText.Get(_soundEnabled ? "AudioMute" : "AudioListen");
        _record.Content = UiText.Get(_recorder is not null ? "AudioStopRecording" : "AudioRecord");
    }

    private void ReportFailure() => _status.Text = UiText.Get("AudioStreamFailed");
    private void ClosePlayback()
    {
        try { _playback?.Dispose(); }
        catch (Exception exception) when (IsAudioError(exception)) { ReportFailure(); }
        finally { _playback = null; }
    }

    private bool CloseRecording()
    {
        try { _recorder?.Dispose(); return true; }
        catch (Exception exception) when (IsAudioError(exception)) { ReportFailure(); return false; }
        finally { _recorder = null; }
    }
    private static bool IsAudioError(Exception exception) => exception is IOException or UnauthorizedAccessException or
        HttpRequestException or InvalidOperationException or ArgumentException or COMException or MmException or NotSupportedException or System.Text.Json.JsonException or TaskCanceledException;
}
