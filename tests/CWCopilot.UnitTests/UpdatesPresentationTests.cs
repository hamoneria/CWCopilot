using System.Net;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.Updates;
using CWCopilot.Storage.Updates;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class UpdatesPresentationTests
{
    [Theory]
    [InlineData("ru", "старый сервер")]
    [InlineData("en", "older server")]
    [InlineData("de", "älterer Server")]
    public void SameNumberOnOldStationDoesNotClaimMatchingBuildAndSmallWindowKeepsStatus(string language, string oldLabel)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Task? completion = null;
            try
            {
                UiText.ApplyLanguage(language);
                using HttpClient http = new(new HealthHandler());
                AgentApiClient client = new(http, new Uri("http://synthetic-update.invalid/"));
                using UpdatesWindow window = new(client);
                FrameworkElement content = (FrameworkElement)window.Content;
                content.Measure(new Size(440, 380)); content.Arrange(new Rect(0, 0, 440, 380)); content.UpdateLayout();
                window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                completion = window.LoadingCompleted;
                PumpUntil(() => window.LoadingCompleted.IsCompleted);
                window.LoadingCompleted.GetAwaiter().GetResult();
                Assert.Contains(Find<TextBlock>(content), text => text.Text.Contains(oldLabel, StringComparison.Ordinal));
                content.UpdateLayout();
                Assert.Contains(Find<ScrollViewer>(content), scroll => scroll.ScrollableHeight > 0);
                Assert.False(Find<Button>(content).Single(button => button.Name == "InstallUpdate").IsEnabled);
                Assert.False(Find<Button>(content).Single(button => button.Name == "RollbackUpdate").IsEnabled);
                window.Close();
                UpdateProgressWindow progress = new();
                progress.Report(new(UpdateStage.WaitingForInstances));
                FrameworkElement progressContent = (FrameworkElement)progress.Content;
                progressContent.Measure(new Size(420, 250)); progressContent.Arrange(new Rect(0, 0, 420, 250)); progressContent.UpdateLayout();
                Assert.Contains(Find<TextBlock>(progressContent), text => text.Text.Contains("90", StringComparison.Ordinal));
                progress.Report(new(UpdateStage.Failed, "verification"));
                Assert.Equal(Visibility.Visible, Find<Button>(progressContent).Single().Visibility);
                Assert.Equal(Visibility.Collapsed, Find<ProgressBar>(progressContent).Single().Visibility);
                progress.Close();
            }
            catch (Exception exception) { failure = exception; }
            finally
            {
                try { if (completion is not null) PumpUntil(() => completion.IsCompleted); }
                catch (Exception exception) { failure ??= exception; }
                UiText.ApplyLanguage("system"); Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }

    [Fact]
    public void ClosingBeforeBackgroundBuildReadFinishesDoesNotTouchClosedWindowOrLeaveDispatcherWork()
    {
        TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ProductBuildIdentity> release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ProductBuildIdentity build = new("1.0.0", new string('A', 64));
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Task? completion = null;
            try
            {
                using HealthHandler handler = new();
                using HttpClient http = new(handler);
                AgentApiClient client = new(http, new Uri("http://synthetic-update.invalid/"));
                using UpdatesWindow window = new(client, () => { entered.TrySetResult(); return release.Task.GetAwaiter().GetResult(); });
                window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                completion = window.LoadingCompleted;
                PumpUntil(() => entered.Task.IsCompleted);
                window.Close();
                release.TrySetResult(build);
                PumpUntil(() => completion.IsCompleted);
                completion.GetAwaiter().GetResult();
                Assert.Equal(0, handler.Requests);
            }
            catch (Exception exception) { failure = exception; }
            finally
            {
                release.TrySetResult(build);
                try { if (completion is not null) PumpUntil(() => completion.IsCompleted); }
                catch (Exception exception) { failure ??= exception; }
                Dispatcher.CurrentDispatcher.InvokeShutdown();
            }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        try { Assert.True(thread.Join(TimeSpan.FromSeconds(15))); }
        finally { release.TrySetResult(build); }
        Assert.Null(failure);
    }

    private static void PumpUntil(Func<bool> done)
    {
        DispatcherFrame frame = new();
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (done() || DateTime.UtcNow >= deadline) frame.Continue = false; };
        timer.Start(); try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
        Assert.True(done());
    }
    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (T item in Find<T>(child)) yield return item;
        }
    }
    private sealed class HealthHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(
                new AgentHealthResponse("1.0", "1.0.0", "Healthy", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow))
            });
        }
    }
}
