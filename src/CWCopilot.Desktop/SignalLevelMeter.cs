using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace CWCopilot.Desktop;

/// <summary>Плавное отображение измеренного уровня; интерполяция не изменяет исходные данные.</summary>
public sealed class SignalLevelMeter : FrameworkElement
{
    private static readonly Brush Track = Freeze(new SolidColorBrush(Color.FromRgb(32, 50, 67)));
    private static readonly Brush Peak = Freeze(new SolidColorBrush(Color.FromRgb(255, 203, 128)));
    private static readonly Brush Fill = Freeze(new LinearGradientBrush(
        Color.FromRgb(30, 155, 164), Color.FromRgb(75, 230, 175), 0));
    private double _displayLevel;
    private double _displayPeak;
    private long _lastFrame;
    private bool _subscribed;
    private readonly DispatcherTimer _idleTimer = new() { Interval = TimeSpan.FromSeconds(2) };

    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(SignalLevelMeter), new PropertyMetadata(0d, OnLevelChanged));
    public static readonly DependencyProperty PeakLevelProperty = DependencyProperty.Register(
        nameof(PeakLevel), typeof(double), typeof(SignalLevelMeter), new PropertyMetadata(0d, OnLevelChanged));

    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public double PeakLevel { get => (double)GetValue(PeakLevelProperty); set => SetValue(PeakLevelProperty, value); }
    internal bool IsAnimationSubscribed => _subscribed;

    public SignalLevelMeter()
    {
        Height = 12;
        Loaded += (_, _) => Animate();
        Unloaded += (_, _) => Stop();
        _idleTimer.Tick += (_, _) => Stop();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        double width = Math.Max(0, ActualWidth);
        double height = Math.Max(0, ActualHeight);
        drawingContext.DrawRoundedRectangle(Track, null, new Rect(0, 0, width, height), 3, 3);
        drawingContext.DrawRoundedRectangle(Fill, null, new Rect(0, 0, width * Math.Clamp(_displayLevel, 0, 100) / 100, height), 3, 3);
        double peakX = Math.Clamp(width * _displayPeak / 100, 0, Math.Max(0, width - 2));
        drawingContext.DrawRectangle(Peak, null, new Rect(peakX, 0, Math.Min(2, width), height));
    }

    private static void OnLevelChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs eventArgs)
    {
        SignalLevelMeter meter = (SignalLevelMeter)dependencyObject;
        if (!meter.IsLoaded)
        {
            meter._displayLevel = meter.Level;
            meter._displayPeak = meter.PeakLevel;
            meter.InvalidateVisual();
            return;
        }
        meter.Animate();
    }

    private void Animate()
    {
        if (!IsLoaded) return;
        _idleTimer.Stop();
        _idleTimer.Start();
        if (_subscribed) return;
        _lastFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
        _subscribed = true;
    }

    private void OnRendering(object? sender, EventArgs eventArgs)
    {
        long now = Stopwatch.GetTimestamp();
        double seconds = Math.Min(0.2, Stopwatch.GetElapsedTime(_lastFrame, now).TotalSeconds);
        _lastFrame = now;
        double target = double.IsFinite(Level) ? Math.Clamp(Level, 0, 100) : 0;
        double targetPeak = double.IsFinite(PeakLevel) ? Math.Clamp(PeakLevel, 0, 100) : 0;
        _displayLevel += (target - _displayLevel) * (1 - Math.Exp(-seconds / (target > _displayLevel ? 0.055 : 0.18)));
        _displayPeak += (targetPeak - _displayPeak) * (1 - Math.Exp(-seconds / 0.065));
        InvalidateVisual();
        if (Math.Abs(target - _displayLevel) < 0.05 && Math.Abs(targetPeak - _displayPeak) < 0.05) Stop();
    }

    private void Stop()
    {
        _idleTimer.Stop();
        if (!_subscribed) return;
        CompositionTarget.Rendering -= OnRendering;
        _subscribed = false;
    }

    private static T Freeze<T>(T value) where T : Freezable
    {
        value.Freeze();
        return value;
    }
}
