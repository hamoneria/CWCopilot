using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CWCopilot.Contracts;

namespace CWCopilot.Desktop;

public sealed class SpectrumFrequencySelectedEventArgs(double frequencyHz) : EventArgs
{
    public double FrequencyHz { get; } = frequencyHz;
}

public sealed class AudioSpectrumWaterfallControl : FrameworkElement
{
    private const double MinimumDbfs = -90;
    private const int MaximumHistoryRows = 128;
    private const int WaterfallPaletteSize = 128;
    private static readonly Brush[] WaterfallPalette = CreateWaterfallPalette();
    private static readonly Brush BackgroundBrush = FrozenBrush(7, 13, 19);
    private static readonly Brush LabelBrush = FrozenBrush(116, 139, 157);
    private static readonly Pen BorderPen = FrozenPen(43, 62, 77, 1);
    private static readonly Pen GridPen = FrozenPen(31, 48, 61, 1);
    private static readonly Pen SpectrumPen = FrozenPen(79, 229, 172, 1.5);
    private static readonly Pen SelectedSignalPen = FrozenPen(120, 222, 251, 1);
    private static readonly Brush SelectedSignalBrush = FrozenBrush(120, 222, 251);
    private static readonly Brush OutsideDecodeBandBrush = CreateOutsideBandBrush();
    private readonly List<double[]> _history = [];
    private WriteableBitmap? _waterfallBitmap;
    private byte[]? _waterfallPixels;
    private double[]? _previousSpectrum;
    private long _frameTimestamp;
    private double _frameIntervalMilliseconds = 100;
    private bool _renderingSubscribed;
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };

    public AudioSpectrumWaterfallControl()
    {
        Focusable = true;
        Cursor = Cursors.Cross;
        ClipToBounds = true;
        Loaded += (_, _) => StartRendering();
        Unloaded += (_, _) => StopRendering();
        _idleTimer.Tick += (_, _) => StopRendering();
    }

    internal int HistoryRowCount => _history.Count;
    internal bool IsAnimationSubscribed => _renderingSubscribed;

    public event EventHandler<SpectrumFrequencySelectedEventArgs>? FrequencySelected;

    public static readonly DependencyProperty SelectedFrequencyHzProperty = DependencyProperty.Register(
        nameof(SelectedFrequencyHz), typeof(double?), typeof(AudioSpectrumWaterfallControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsSelectionEnabledProperty = DependencyProperty.Register(
        nameof(IsSelectionEnabled), typeof(bool), typeof(AudioSpectrumWaterfallControl), new PropertyMetadata(false));

    public double? SelectedFrequencyHz
    {
        get => (double?)GetValue(SelectedFrequencyHzProperty);
        set => SetValue(SelectedFrequencyHzProperty, value);
    }

    public bool IsSelectionEnabled
    {
        get => (bool)GetValue(IsSelectionEnabledProperty);
        set => SetValue(IsSelectionEnabledProperty, value);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        if (!IsSelectionEnabled || Frame is null || ActualWidth <= 0) return;
        double ratio = Math.Clamp(e.GetPosition(this).X / ActualWidth, 0, 1);
        double frequency = Frame.MinimumFrequencyHz + (Frame.MaximumFrequencyHz - Frame.MinimumFrequencyHz) * ratio;
        if (frequency is < 300 or > 1200) return;
        FrequencySelected?.Invoke(this, new SpectrumFrequencySelectedEventArgs(frequency));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!IsSelectionEnabled || Frame is null || e.Key is not (Key.Left or Key.Right)) return;
        double frequency = Math.Clamp((SelectedFrequencyHz ?? 700) + (e.Key == Key.Left ? -10 : 10),
            Math.Max(300, Frame.MinimumFrequencyHz), Math.Min(1200, Frame.MaximumFrequencyHz));
        FrequencySelected?.Invoke(this, new SpectrumFrequencySelectedEventArgs(frequency));
        e.Handled = true;
    }

    public static readonly DependencyProperty FrameProperty = DependencyProperty.Register(
        nameof(Frame),
        typeof(AgentAudioVisualizationFrame),
        typeof(AudioSpectrumWaterfallControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnFrameChanged));

    public AgentAudioVisualizationFrame? Frame
    {
        get => (AgentAudioVisualizationFrame?)GetValue(FrameProperty);
        set => SetValue(FrameProperty, value);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        double width = Math.Max(1, ActualWidth);
        double height = Math.Max(1, ActualHeight);
        drawingContext.DrawRoundedRectangle(
            BackgroundBrush,
            BorderPen,
            new Rect(0, 0, width, height),
            5,
            5);

        double spectrumHeight = Math.Min(height, Math.Max(42, height * 0.46));
        DrawGrid(drawingContext, width, spectrumHeight);
        DrawSpectrum(drawingContext, width, spectrumHeight);
        DrawWaterfall(drawingContext, width, spectrumHeight, height - spectrumHeight);
        if (Frame is { } spectrumFrame && spectrumFrame.MaximumFrequencyHz > spectrumFrame.MinimumFrequencyHz)
        {
            double span = spectrumFrame.MaximumFrequencyHz - spectrumFrame.MinimumFrequencyHz;
            double start = Math.Clamp((300 - spectrumFrame.MinimumFrequencyHz) / span * width, 0, width);
            double end = Math.Clamp((1200 - spectrumFrame.MinimumFrequencyHz) / span * width, 0, width);
            drawingContext.DrawRectangle(OutsideDecodeBandBrush, null, new Rect(0, 0, start, height));
            drawingContext.DrawRectangle(OutsideDecodeBandBrush, null, new Rect(end, 0, width - end, height));
        }
        if (SelectedFrequencyHz is double selected && Frame is { } frame &&
            selected >= frame.MinimumFrequencyHz && selected <= frame.MaximumFrequencyHz &&
            frame.MaximumFrequencyHz > frame.MinimumFrequencyHz)
        {
            double x = width * (selected - frame.MinimumFrequencyHz) / (frame.MaximumFrequencyHz - frame.MinimumFrequencyHz);
            drawingContext.DrawLine(SelectedSignalPen, new Point(x, 0), new Point(x, height));
            drawingContext.DrawRoundedRectangle(SelectedSignalBrush, null,
                new Rect(Math.Max(0, x - 3), 0, 6, 5), 2, 2);
        }
    }

    private static void OnFrameChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs eventArgs)
    {
        AudioSpectrumWaterfallControl control = (AudioSpectrumWaterfallControl)dependencyObject;
        if (eventArgs.NewValue is AgentAudioVisualizationFrame frame &&
            frame.SpectrumDbfs.Length > 0)
        {
            long now = Stopwatch.GetTimestamp();
            if (control._frameTimestamp != 0)
                control._frameIntervalMilliseconds = Math.Clamp(
                    Stopwatch.GetElapsedTime(control._frameTimestamp, now).TotalMilliseconds, 33, 200);
            control._frameTimestamp = now;
            control._previousSpectrum = (eventArgs.OldValue as AgentAudioVisualizationFrame)?.SpectrumDbfs;
            if (eventArgs.OldValue is AgentAudioVisualizationFrame previous &&
                (previous.MinimumFrequencyHz != frame.MinimumFrequencyHz ||
                 previous.MaximumFrequencyHz != frame.MaximumFrequencyHz ||
                 previous.SpectrumDbfs.Length != frame.SpectrumDbfs.Length))
            {
                control._history.Clear();
                control._previousSpectrum = null;
                control._waterfallBitmap = null;
                control._waterfallPixels = null;
            }
            control._history.Add((double[])frame.SpectrumDbfs.Clone());
            while (control._history.Count > MaximumHistoryRows)
            {
                control._history.RemoveAt(0);
            }
            control.UpdateWaterfallBitmap(frame.SpectrumDbfs.Length);
            control.StartRendering();
        }
        else
        {
            control._history.Clear();
            control._waterfallBitmap = null;
            control._waterfallPixels = null;
            control._previousSpectrum = null;
            control.StopRendering();
        }
        control.InvalidateVisual();
    }

    private double FrameProgress => !IsLoaded || _frameTimestamp == 0 ? 1 : Math.Clamp(
        Stopwatch.GetElapsedTime(_frameTimestamp).TotalMilliseconds / _frameIntervalMilliseconds, 0, 1);

    private void StartRendering()
    {
        if (!IsLoaded || Frame is null || _frameTimestamp == 0 ||
            Stopwatch.GetElapsedTime(_frameTimestamp).TotalMilliseconds >= 200) return;
        _idleTimer.Stop();
        _idleTimer.Start();
        if (_renderingSubscribed) return;
        CompositionTarget.Rendering += OnRendering;
        _renderingSubscribed = true;
    }

    private void StopRendering()
    {
        _idleTimer.Stop();
        if (!_renderingSubscribed) return;
        CompositionTarget.Rendering -= OnRendering;
        _renderingSubscribed = false;
    }

    private void OnRendering(object? sender, EventArgs eventArgs)
    {
        InvalidateVisual();
        if (!IsLoaded || Stopwatch.GetElapsedTime(_frameTimestamp).TotalMilliseconds >= 200)
            StopRendering();
    }

    private void UpdateWaterfallBitmap(int bins)
    {
        int stride = bins * 4;
        if (_waterfallPixels is null || _waterfallBitmap is null || _waterfallBitmap.PixelWidth != bins)
        {
            _waterfallPixels = new byte[stride * MaximumHistoryRows];
            _waterfallBitmap = new WriteableBitmap(bins, MaximumHistoryRows, 96, 96, PixelFormats.Pbgra32, null);
        }
        byte[] pixels = _waterfallPixels;
        Buffer.BlockCopy(pixels, stride, pixels, 0, pixels.Length - stride);
        double[] row = _history[^1];
        for (int bin = 0; bin < bins; bin++)
        {
            Color color = ((SolidColorBrush)MapWaterfallBrush(row[bin])).Color;
            int offset = pixels.Length - stride + bin * 4;
            pixels[offset] = color.B;
            pixels[offset + 1] = color.G;
            pixels[offset + 2] = color.R;
            pixels[offset + 3] = 255;
        }
        _waterfallBitmap.WritePixels(new Int32Rect(0, 0, bins, MaximumHistoryRows), pixels, stride, 0);
    }

    private void DrawGrid(DrawingContext drawingContext, double width, double height)
    {
        for (int part = 1; part < 4; part++)
        {
            double x = width * part / 3d;
            drawingContext.DrawLine(GridPen, new Point(x, 0), new Point(x, height));
        }
        for (int part = 1; part < 3; part++)
        {
            double y = height * part / 3d;
            drawingContext.DrawLine(GridPen, new Point(0, y), new Point(width, y));
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double minimumHz = Frame?.MinimumFrequencyHz ?? 0;
        double maximumHz = Frame?.MaximumFrequencyHz ?? 3_000;
        for (int part = 0; part <= 3; part++)
        {
            double frequencyHz =
                minimumHz + ((maximumHz - minimumHz) * part / 3d);
            FormattedText label = new(
                FormatFrequency(frequencyHz),
                System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                new Typeface("Segoe UI"),
                9,
                LabelBrush,
                pixelsPerDip);
            double x = Math.Clamp(
                (width * part / 3d) - (label.Width / 2),
                0,
                Math.Max(0, width - label.Width - 2));
            drawingContext.DrawText(label, new Point(x, height - label.Height - 1));
        }
    }

    private void DrawSpectrum(DrawingContext drawingContext, double width, double height)
    {
        if (Frame?.SpectrumDbfs is not { Length: > 1 } spectrum)
        {
            return;
        }

        StreamGeometry geometry = new();
        double progress = FrameProgress;
        using (StreamGeometryContext context = geometry.Open())
        {
            for (int index = 0; index < spectrum.Length; index++)
            {
                double x = width * index / (spectrum.Length - 1d);
                double level = _previousSpectrum is { } previous && previous.Length == spectrum.Length
                    ? previous[index] + ((spectrum[index] - previous[index]) * progress) : spectrum[index];
                double y = MapLevelToY(level, Math.Max(0, height - 12));
                if (index == 0)
                {
                    context.BeginFigure(new Point(x, y), false, false);
                }
                else
                {
                    context.LineTo(new Point(x, y), true, false);
                }
            }
        }
        geometry.Freeze();
        drawingContext.DrawGeometry(
            null,
            SpectrumPen,
            geometry);
    }

    private void DrawWaterfall(
        DrawingContext drawingContext,
        double width,
        double top,
        double height)
    {
        if (_waterfallBitmap is null || height <= 1)
        {
            return;
        }

        double rowHeight = height / MaximumHistoryRows;
        double offset = (1 - FrameProgress) * rowHeight;
        drawingContext.PushClip(new RectangleGeometry(new Rect(0, top, width, height)));
        drawingContext.DrawImage(_waterfallBitmap, new Rect(0, top + offset, width, height));
        drawingContext.Pop();
    }

    private static double MapLevelToY(double dbfs, double height)
    {
        double normalized = Math.Clamp((dbfs - MinimumDbfs) / -MinimumDbfs, 0, 1);
        return height * (1 - normalized);
    }

    private static Color MapWaterfallColor(double dbfs)
    {
        double value = Math.Clamp((dbfs - MinimumDbfs) / -MinimumDbfs, 0, 1);
        return value switch
        {
            < 0.25 => Blend(Color.FromRgb(4, 10, 20), Color.FromRgb(15, 42, 88), value / 0.25),
            < 0.50 => Blend(Color.FromRgb(15, 42, 88), Color.FromRgb(19, 150, 160), (value - 0.25) / 0.25),
            < 0.75 => Blend(Color.FromRgb(19, 150, 160), Color.FromRgb(242, 196, 63), (value - 0.50) / 0.25),
            _ => Blend(Color.FromRgb(242, 196, 63), Color.FromRgb(245, 67, 72), (value - 0.75) / 0.25)
        };
    }

    private static Color Blend(Color from, Color to, double amount) => Color.FromRgb(
        (byte)Math.Round(from.R + ((to.R - from.R) * amount)),
        (byte)Math.Round(from.G + ((to.G - from.G) * amount)),
        (byte)Math.Round(from.B + ((to.B - from.B) * amount)));

    private static Brush MapWaterfallBrush(double dbfs)
    {
        double value = Math.Clamp((dbfs - MinimumDbfs) / -MinimumDbfs, 0, 1);
        int index = Math.Clamp(
            (int)Math.Round(value * (WaterfallPaletteSize - 1)),
            0,
            WaterfallPaletteSize - 1);
        return WaterfallPalette[index];
    }

    private static Brush[] CreateWaterfallPalette() =>
        Enumerable.Range(0, WaterfallPaletteSize)
            .Select(index =>
            {
                double dbfs = MinimumDbfs +
                    ((-MinimumDbfs * index) / (WaterfallPaletteSize - 1d));
                SolidColorBrush brush = new(MapWaterfallColor(dbfs));
                brush.Freeze();
                return (Brush)brush;
            })
            .ToArray();

    private static string FormatFrequency(double frequencyHz) =>
        frequencyHz >= 1_000
            ? $"{frequencyHz / 1_000:0.#}k"
            : $"{frequencyHz:0}";

    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
    {
        SolidColorBrush brush = new(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush CreateOutsideBandBrush()
    {
        SolidColorBrush brush = new(Color.FromArgb(115, 10, 17, 27));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(byte r, byte g, byte b, double thickness)
    {
        Pen pen = new(FrozenBrush(r, g, b), thickness);
        pen.Freeze();
        return pen;
    }
}
