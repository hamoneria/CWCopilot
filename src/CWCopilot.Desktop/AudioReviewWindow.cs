using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CWCopilot.Audio.Analysis;
using CWCopilot.Desktop.Localization;
using NAudio;
using NAudio.Wave;

namespace CWCopilot.Desktop;

internal sealed class AudioReviewWindow : Window, IDisposable
{
    private readonly string _file;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10) };
    private readonly ListBox _messages = new() { MinHeight = 80 };
    private readonly Slider _position = new() { Minimum = 0, IsMoveToPointEnabled = true, Margin = new Thickness(0, 10, 0, 10) };
    private readonly RecordingWaveform _waveform = new() { Height = 110 };
    private readonly TextBox _tone = new() { Text = "700", Width = 75, Margin = new Thickness(8, 0, 8, 0) };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private AudioFileReader? _reader;
    private WaveOutEvent? _player;
    private bool _positionFromTimer;
    private bool _decoding;
    private bool _disposed;

    public AudioReviewWindow(string filePath)
    {
        _file = filePath;
        _lifetimeToken = _lifetime.Token;
        Title = UiText.Get("AudioReviewTitle"); Width = 900; Height = 620; MinWidth = 520; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CWCopilot.Desktop;component/Themes/OperatorTheme.xaml", UriKind.Relative)
        });
        Background = new SolidColorBrush(Color.FromRgb(8, 15, 26));
        Foreground = new SolidColorBrush(Color.FromRgb(237, 245, 251));
        _messages.Background = new SolidColorBrush(Color.FromRgb(13, 25, 38));
        _messages.Foreground = Foreground;
        _messages.BorderBrush = new SolidColorBrush(Color.FromRgb(44, 64, 80));
        Style itemStyle = new(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(10, 8, 10, 8)));
        itemStyle.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        _messages.ItemContainerStyle = itemStyle;
        FrameworkElementFactory text = new(typeof(TextBlock));
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetBinding(TextBlock.TextProperty, new Binding("."));
        _messages.ItemTemplate = new DataTemplate { VisualTree = text };
        ScrollViewer.SetHorizontalScrollBarVisibility(_messages, ScrollBarVisibility.Disabled);
        Grid grid = new() { Margin = new Thickness(24) };
        foreach (GridLength height in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1, GridUnitType.Star) })
            grid.RowDefinitions.Add(new RowDefinition { Height = height });
        Add(grid, new TextBlock { Text = Path.GetFileName(filePath), FontSize = 22, TextWrapping = TextWrapping.Wrap }, 0);
        Add(grid, _waveform, 1);
        Add(grid, _position, 2);
        WrapPanel controls = new();
        Button play = new() { Content = UiText.Get("AudioPlayRecording"), Margin = new Thickness(0, 0, 8, 0) };
        Button pause = new() { Content = UiText.Get("AudioPauseRecording"), Margin = new Thickness(0, 0, 18, 0) };
        Button decode = new() { Content = UiText.Get("AudioDecodeRecording") };
        controls.Children.Add(play); controls.Children.Add(pause);
        controls.Children.Add(new TextBlock { Text = UiText.Get("AudioDecodeTone"), VerticalAlignment = VerticalAlignment.Center });
        controls.Children.Add(_tone); controls.Children.Add(decode);
        Add(grid, controls, 3); Add(grid, _status, 4); Add(grid, _messages, 5); Content = grid;
        _messages.MouseDoubleClick += (_, _) =>
        {
            if (_messages.SelectedItem is DecodedRow selected) Seek(selected.Result.StartOffset.TotalSeconds);
        };
        _position.PreviewMouseLeftButtonUp += (_, _) => Seek(_position.Value);
        _position.PreviewKeyUp += (_, _) => Seek(_position.Value);
        _position.ValueChanged += (_, _) =>
        {
            _waveform.Position = _position.Maximum > 0 ? _position.Value / _position.Maximum : 0;
            if (!_positionFromTimer) _status.Text = UiText.Format("AudioReviewPosition", TimeSpan.FromSeconds(_position.Value).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture));
        };
        play.Click += (_, _) =>
        {
            try
            {
                if (_reader is null)
                {
                    _reader = new AudioFileReader(_file);
                    _player = new WaveOutEvent { DesiredLatency = 100 };
                    _player.Init(_reader);
                    _reader.CurrentTime = TimeSpan.FromSeconds(_position.Value);
                }
                _player!.Play(); _timer.Start();
            }
            catch (Exception exception) when (IsAudioError(exception))
            {
                ClosePlayback();
                _status.Text = UiText.Get("AudioReviewFailed");
            }
        };
        pause.Click += (_, _) =>
        {
            _timer.Stop();
            try { _player?.Pause(); }
            catch (Exception exception) when (IsAudioError(exception))
            { ClosePlayback(); _status.Text = UiText.Get("AudioReviewFailed"); }
        };
        decode.Click += async (_, _) =>
        {
            if (_decoding) return;
            if (!double.TryParse(_tone.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out double frequency) || frequency is < 300 or > 1200)
            { _status.Text = UiText.Get("AudioInvalidTone"); return; }
            _decoding = true; decode.IsEnabled = false; _status.Text = UiText.Get("AudioDecodingRecording");
            try
            {
                IReadOnlyList<CwAudioDecodeResult> results = await Task.Run(() => WaveFileCwStreamDecoder.Decode(
                    _file, targetToneFrequency: frequency, cancellationToken: _lifetimeToken), _lifetimeToken).ConfigureAwait(true);
                _messages.ItemsSource = results.Select(result => new DecodedRow(result)).ToArray();
                _status.Text = UiText.Format("AudioDecodedCount", results.Count);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception exception) when (IsAudioError(exception)) { _status.Text = UiText.Get("AudioReviewFailed"); }
            finally { _decoding = false; decode.IsEnabled = true; }
        };
        _timer.Tick += (_, _) =>
        {
            if (_reader is null || Mouse.LeftButton == MouseButtonState.Pressed) return;
            _positionFromTimer = true; _position.Value = _reader.CurrentTime.TotalSeconds; _positionFromTimer = false;
        };
        Loaded += async (_, _) =>
        {
            try
            {
                (double seconds, double[] peaks) = await Task.Run(() => ReadWaveform(_file, _lifetimeToken), _lifetimeToken).ConfigureAwait(true);
                _position.Maximum = seconds; _waveform.Peaks = peaks;
                _status.Text = UiText.Get("AudioReviewExplanation");
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            catch (Exception exception) when (IsAudioError(exception)) { _status.Text = UiText.Get("AudioReviewFailed"); }
        };
        Closed += (_, _) => Dispose();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel(); _timer.Stop(); ClosePlayback();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private void Seek(double seconds)
    {
        seconds = Math.Clamp(seconds, 0, _position.Maximum);
        _position.Value = seconds;
        try { if (_reader is not null) _reader.CurrentTime = TimeSpan.FromSeconds(seconds); }
        catch (Exception exception) when (IsAudioError(exception))
        { ClosePlayback(); _status.Text = UiText.Get("AudioReviewFailed"); }
    }

    private void ClosePlayback()
    {
        _timer.Stop();
        try { _player?.Stop(); }
        catch (Exception exception) when (IsAudioError(exception)) { }
        try { _player?.Dispose(); }
        catch (Exception exception) when (IsAudioError(exception)) { }
        finally { _player = null; }
        try { _reader?.Dispose(); }
        catch (Exception exception) when (IsAudioError(exception)) { }
        finally { _reader = null; }
    }

    private static void Add(Grid grid, UIElement element, int row) { Grid.SetRow(element, row); grid.Children.Add(element); }

    private static (double Seconds, double[] Peaks) ReadWaveform(string file, CancellationToken cancellationToken)
    {
        using AudioFileReader reader = new(file);
        double[] peaks = new double[600];
        long total = Math.Max(1, (long)(reader.TotalTime.TotalSeconds * reader.WaveFormat.SampleRate * reader.WaveFormat.Channels));
        float[] buffer = new float[reader.WaveFormat.SampleRate * reader.WaveFormat.Channels];
        long position = 0;
        int count;
        while ((count = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (int index = 0; index < count; index++)
            {
                int bin = (int)Math.Min(peaks.Length - 1, (position + index) * peaks.Length / total);
                peaks[bin] = Math.Max(peaks[bin], Math.Abs(buffer[index]));
            }
            position += count;
        }
        return (reader.TotalTime.TotalSeconds, peaks);
    }

    private static bool IsAudioError(Exception exception) => exception is IOException or UnauthorizedAccessException or
        InvalidOperationException or ArgumentException or COMException or MmException or NotSupportedException;

    private sealed record DecodedRow(CwAudioDecodeResult Result)
    {
        public override string ToString() => $"{Result.StartOffset:mm\\:ss}   {Result.Text}   ·   {Result.ToneFrequency:F0} Hz   ·   {Result.Confidence:P0}";
    }

    private sealed class RecordingWaveform : FrameworkElement
    {
        private double[] _peaks = [];
        private double _position;
        public double[] Peaks { get => _peaks; set { _peaks = value; InvalidateVisual(); } }
        public double Position { get => _position; set { _position = value; InvalidateVisual(); } }
        protected override void OnRender(DrawingContext drawingContext)
        {
            base.OnRender(drawingContext);
            drawingContext.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(11, 20, 29)), null,
                new Rect(0, 0, ActualWidth, ActualHeight), 8, 8);
            Pen signal = new(new SolidColorBrush(Color.FromRgb(57, 220, 188)), Math.Max(1, ActualWidth / Math.Max(1, _peaks.Length) - 0.5));
            for (int index = 0; index < _peaks.Length; index++)
            {
                double x = ActualWidth * index / _peaks.Length;
                double extent = Math.Max(1, _peaks[index] * ActualHeight * 0.44);
                drawingContext.DrawLine(signal, new(x, ActualHeight / 2 - extent), new(x, ActualHeight / 2 + extent));
            }
            drawingContext.DrawLine(new Pen(Brushes.White, 2), new(ActualWidth * _position, 4), new(ActualWidth * _position, ActualHeight - 4));
        }
    }
}
