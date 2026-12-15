using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace CWCopilot.Desktop;

/// <summary>Огибающая измеренного CW: отсчёты приходят с сервера, текст не используется для синтеза.</summary>
public sealed class CwEnvelopeTraceControl : FrameworkElement
{
    private const int SampleCapacity = 400;
    private static readonly Brush Background = CreateBrush(10, 20, 31);
    private static readonly Pen Trace = CreatePen(83, 220, 201, 1.5);
    private readonly Queue<float> _history = new(SampleCapacity);
    private long _frameTimestamp;
    private bool _subscribed;
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(1) };

    public static readonly DependencyProperty SamplesProperty = DependencyProperty.Register(
        nameof(Samples), typeof(float[]), typeof(CwEnvelopeTraceControl),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnSamplesChanged));

    public float[]? Samples { get => (float[]?)GetValue(SamplesProperty); set => SetValue(SamplesProperty, value); }
    internal int HistorySampleCount => _history.Count;
    internal bool IsAnimationSubscribed => _subscribed;

    public CwEnvelopeTraceControl()
    {
        ClipToBounds = true;
        Loaded += (_, _) => Start();
        Unloaded += (_, _) => Stop();
        _idleTimer.Tick += (_, _) =>
        {
            _history.Clear();
            Stop();
            InvalidateVisual();
        };
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        drawingContext.DrawRoundedRectangle(Background, null, new Rect(RenderSize), 4, 4);
        if (_history.Count == 0 || ActualWidth <= 0 || ActualHeight <= 0) return;
        double elapsed = IsLoaded ? Math.Min(0.1, Stopwatch.GetElapsedTime(_frameTimestamp).TotalSeconds) : 0;
        double sampleWidth = ActualWidth / SampleCapacity;
        double left = (SampleCapacity - _history.Count) * sampleWidth - elapsed * 100 * sampleWidth;
        StreamGeometry geometry = new();
        using (StreamGeometryContext context = geometry.Open())
        {
            int index = 0;
            foreach (float sample in _history)
            {
                double level = float.IsFinite(sample) ? Math.Clamp(sample, 0, 1) : 0;
                Point point = new(left + index * sampleWidth, 2 + (1 - level) * Math.Max(0, ActualHeight - 4));
                if (index == 0) context.BeginFigure(point, false, false);
                else context.LineTo(point, true, false);
                index++;
            }
        }
        geometry.Freeze();
        drawingContext.DrawGeometry(null, Trace, geometry);
    }

    private static void OnSamplesChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        CwEnvelopeTraceControl control = (CwEnvelopeTraceControl)dependencyObject;
        if (eventArgs.NewValue is float[] samples)
        {
            if (samples.Length == 0) return;
            foreach (float sample in samples) control._history.Enqueue(sample);
            while (control._history.Count > SampleCapacity) control._history.Dequeue();
            control._frameTimestamp = Stopwatch.GetTimestamp();
            control.Start();
        }
        else
        {
            control._history.Clear();
            control.Stop();
        }
    }

    private void Start()
    {
        if (!IsLoaded || _history.Count == 0) return;
        _idleTimer.Stop();
        _idleTimer.Start();
        if (_subscribed) return;
        CompositionTarget.Rendering += OnRendering;
        _subscribed = true;
    }

    private void Stop()
    {
        _idleTimer.Stop();
        StopAnimation();
    }

    private void StopAnimation()
    {
        if (!_subscribed) return;
        CompositionTarget.Rendering -= OnRendering;
        _subscribed = false;
    }

    private void OnRendering(object? sender, EventArgs eventArgs)
    {
        InvalidateVisual();
        if (Stopwatch.GetElapsedTime(_frameTimestamp).TotalMilliseconds >= 150) StopAnimation();
    }

    private static SolidColorBrush CreateBrush(byte red, byte green, byte blue)
    {
        SolidColorBrush brush = new(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(byte red, byte green, byte blue, double thickness)
    {
        Pen pen = new(CreateBrush(red, green, blue), thickness);
        pen.Freeze();
        return pen;
    }
}
