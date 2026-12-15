using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CWCopilot.Contracts;
using CWCopilot.Desktop;

namespace CWCopilot.UnitTests;

public sealed class AudioSpectrumWaterfallControlTests
{
    [Fact]
    public void AnimationStopsWhenFramesStopOrControlUnloads()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Window? window = null;
            try
            {
                AudioSpectrumWaterfallControl control = new();
                window = new()
                {
                    Content = control,
                    Width = 120,
                    Height = 100,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Title = "Synthetic rendering check"
                };
                window.Show();
                WaitForLoadState(control, loaded: true);
                AgentAudioVisualizationFrame frame = new(-50, -40, 0, 3000, [-60, -40, -60]);
                control.Frame = frame;
                Assert.True(control.IsAnimationSubscribed);
                Pump(TimeSpan.FromMilliseconds(400));
                Assert.False(control.IsAnimationSubscribed);
                control.Frame = frame with { RmsDbfs = -49 };
                Assert.True(control.IsAnimationSubscribed);
                window.Content = null;
                WaitForLoadState(control, loaded: false);
                Assert.False(control.IsAnimationSubscribed);
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
    }

    private static void WaitForLoadState(FrameworkElement control, bool loaded)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (control.IsLoaded != loaded && timer.Elapsed < TimeSpan.FromSeconds(2))
            Pump(TimeSpan.FromMilliseconds(10));
        Assert.Equal(loaded, control.IsLoaded);
    }

    private static void Pump(TimeSpan duration)
    {
        DispatcherFrame frame = new();
        DispatcherTimer timer = new() { Interval = duration };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    [Fact]
    public void NarrowControlRendersAndScaleChangesDiscardIncompatibleHistory()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                AudioSpectrumWaterfallControl control = new();
                AgentAudioVisualizationFrame frame = new(-50, -40, 0, 3000, [-60, -40, -60]);
                control.Frame = frame;
                control.Frame = frame with { RmsDbfs = -49 };
                Assert.Equal(2, control.HistoryRowCount);
                control.Frame = frame with { MaximumFrequencyHz = 2000 };
                Assert.Equal(1, control.HistoryRowCount);
                control.Frame = frame with { SpectrumDbfs = [-50, -40] };
                Assert.Equal(1, control.HistoryRowCount);
                control.Measure(new Size(1, 1));
                control.Arrange(new Rect(0, 0, 1, 1));
                RenderTargetBitmap bitmap = new(1, 1, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(control);
                Assert.True(control.ClipToBounds);
                control.Frame = null;
                Assert.Equal(0, control.HistoryRowCount);
            }
            catch (Exception exception) { failure = exception; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
    }
}
