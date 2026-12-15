using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using Xunit.Abstractions;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class OperatorVisualPerformanceTests(ITestOutputHelper output)
{
    [Fact]
    public void SyntheticLiveFramesKeepHistoryBoundedAndDispatcherResponsive()
    {
        Exception? failure = null;
        string? report = null;
        Thread thread = new(() =>
        {
            Window? window = null;
            try
            {
                AudioSpectrumWaterfallControl spectrum = new() { Height = 210 };
                CwEnvelopeTraceControl trace = new() { Height = 35 };
                SignalLevelMeter meter = new();
                StackPanel panel = new();
                panel.Children.Add(spectrum); panel.Children.Add(trace); panel.Children.Add(meter);
                double[] bins = Enumerable.Range(0, 256).Select(bin =>
                    -82 + 60 * Math.Exp(-Math.Pow((bin - 60) / 1.5, 2))).ToArray();
                for (int index = 0; index < 160; index++) Apply(index);
                const int measuredFrames = 1024;
                long allocationStart = GC.GetAllocatedBytesForCurrentThread();
                Stopwatch updateWatch = Stopwatch.StartNew();
                for (int index = 0; index < measuredFrames; index++) Apply(index);
                updateWatch.Stop();
                long allocatedPerFrame = (GC.GetAllocatedBytesForCurrentThread() - allocationStart) / measuredFrames;
                Assert.Equal(128, spectrum.HistoryRowCount);
                Assert.Equal(400, trace.HistorySampleCount);
                Assert.InRange(allocatedPerFrame, 0, 20_000);

                window = new Window
                {
                    Content = panel,
                    Width = 720,
                    Height = 360,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    Title = "Синтетическая проверка UI"
                };
                window.Show();
                Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
                List<double> latency = [];
                Task workload = Task.Run(async () =>
                {
                    for (int index = 0; index < 80; index++)
                    {
                        int current = index;
                        await dispatcher.InvokeAsync(() => Apply(current), DispatcherPriority.Background);
                        long posted = Stopwatch.GetTimestamp();
                        await dispatcher.InvokeAsync(() => latency.Add(Stopwatch.GetElapsedTime(posted).TotalMilliseconds), DispatcherPriority.Input);
                        await Task.Delay(50).ConfigureAwait(false);
                    }
                });
                PumpUntil(() => workload.IsCompleted, TimeSpan.FromSeconds(15));
                workload.GetAwaiter().GetResult();
                PumpUntil(() => !spectrum.IsAnimationSubscribed && !trace.IsAnimationSubscribed && !meter.IsAnimationSubscribed,
                    TimeSpan.FromSeconds(3));
                PumpUntil(() => trace.HistorySampleCount == 0, TimeSpan.FromSeconds(3));
                Assert.Equal(80, latency.Count);
                double[] ordered = latency.Order().ToArray();
                double p95 = ordered[(int)Math.Ceiling(ordered.Length * 0.95) - 1];
                Assert.InRange(p95, 0, 500);
                report = string.Create(CultureInfo.InvariantCulture,
                    $"Синтетические метрики UI; радио, сеть и аудиоустройство не используются.\n256 bins спектра; 128 строк водопада; 400 отсчётов огибающей.\nПакетная обработка {measuredFrames} кадров: {updateWatch.Elapsed.TotalMilliseconds / measuredFrames:F3} мс/кадр; managed allocation: {allocatedPerFrame} байт/кадр.\nЖивой поток: 80 кадров с заданной частотой 20 Гц; Dispatcher Input p95: {p95:F3} мс; максимум: {ordered[^1]:F3} мс.\nПосле окончания данных анимации остановлены. Это измерение процесса/Dispatcher, не физического FPS экрана.\n");
                string? directory = Environment.GetEnvironmentVariable("CWCOPILOT_UI_ARTIFACT_DIRECTORY");
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(Path.Combine(directory, "synthetic-ui-performance.txt"), report);
                }
                panel.Children.Clear();
                PumpUntil(() => !spectrum.IsAnimationSubscribed && !trace.IsAnimationSubscribed && !meter.IsAnimationSubscribed,
                    TimeSpan.FromSeconds(1));

                void Apply(int index)
                {
                    spectrum.Frame = new AgentAudioVisualizationFrame(-28, -12, 0, 3000, bins);
                    trace.Samples = Enumerable.Range(0, 10).Select(sample => (sample + index) % 7 < 4 ? 0.8f : 0.02f).ToArray();
                    meter.Level = index % 2 == 0 ? 62 : 20;
                    meter.PeakLevel = index % 2 == 0 ? 85 : 42;
                }
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Измерение синтетического UI не завершилось.");
        if (report is not null) output.WriteLine(report);
        Assert.Null(failure);
    }

    private static void PumpUntil(Func<bool> complete, TimeSpan timeout)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        DispatcherFrame frame = new();
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) =>
        {
            if (complete() || elapsed.Elapsed >= timeout) { timer.Stop(); frame.Continue = false; }
        };
        timer.Start();
        Dispatcher.PushFrame(frame);
        Assert.True(complete(), "Dispatcher не завершил сценарий за отведённое время.");
    }
}
