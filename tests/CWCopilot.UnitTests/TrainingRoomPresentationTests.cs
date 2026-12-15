using System.Net;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class TrainingRoomPresentationTests
{
    [Fact]
    public void OpeningSecondStationReusesItsProfileAndCanReturnToTheHost()
    {
        LaunchProfile host = new() { Training = true, HostsTrainingRoom = true };
        LaunchProfile peer = new() { Training = true, RoomUrl = $"http://127.0.0.1:{host.Port}/" };
        LaunchProfile monitor = peer with { Id = Guid.NewGuid().ToString("N"), MonitorOnly = true };
        LaunchProfile client = peer with { Id = Guid.NewGuid().ToString("N"), Role = LaunchRole.Client };
        LaunchProfile unrelated = new() { Training = true, HostsTrainingRoom = true, Port = host.Port + 1 };
        LaunchProfile[] profiles = [host, monitor, client, unrelated, peer];
        Assert.Same(peer, TrainingRoomWindow.FindSecondStation(profiles, host));
        Assert.Same(host, TrainingRoomWindow.FindSecondStation(profiles, peer));
        Assert.Null(TrainingRoomWindow.FindSecondStation(profiles, unrelated));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void RemoteTrainingRoomShowsSavedConditionsPermissionsAndVisibleResult(bool readOnly, bool unavailable)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                UiText.ApplyLanguage("ru");
                using RoomHandler handler = new(unavailable);
                using HttpClient http = new(handler);
                AgentApiClient agent = new(http, new Uri("http://synthetic-training.invalid/"));
                using TrainingRoomWindow window = new(agent, readOnly, true,
                    new LaunchProfile { Name = "Synthetic client", Role = LaunchRole.Client });
                FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                content.Measure(new Size(440, 360));
                content.Arrange(new Rect(0, 0, 440, 360));
                content.UpdateLayout();
                TextBlock status = Find<TextBlock>(content).Single(item => item.Name == "TrainingStatus");
                window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                PumpUntil(() => status.Text != UiText.Get("Loading"));
                content.UpdateLayout();

                Rect bounds = status.TransformToAncestor(content).TransformBounds(new Rect(status.RenderSize));
                Assert.InRange(bounds.Bottom, 1, 360);
                Assert.InRange(bounds.Right, 1, 440);
                Assert.Contains(Find<ScrollViewer>(content), scroll => scroll.ScrollableHeight > 0);
                Button play = Find<Button>(content).Single(button => Equals(button.Content, UiText.Get("TrainingPlay")));
                Button replay = Find<Button>(content).Single(button => Equals(button.Content, UiText.Get("TrainingReplayWave")));
                Assert.Equal(!readOnly && !unavailable, play.IsEnabled);
                Assert.Equal(!readOnly && !unavailable, replay.IsEnabled);
                if (unavailable)
                {
                    Assert.Equal(UiText.Get("TrainingReadFailed"), status.Text);
                    handler.Unavailable = false;
                    Find<Button>(content).Single(button => Equals(button.Content, UiText.Get("Refresh")))
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    PumpUntil(() => status.Text == UiText.Get("StationConnected"));
                    Assert.True(play.IsEnabled);
                }
                else
                {
                    ComboBox conditions = Find<ComboBox>(content).First();
                    Assert.Equal(2, conditions.SelectedIndex);
                    Assert.Equal(!readOnly, conditions.IsEnabled);
                }
                Expander faults = Find<Expander>(content).Single();
                faults.IsExpanded = true;
                content.UpdateLayout();
                CheckBox stuck = Find<CheckBox>(content).Single(button => Equals(button.Content, UiText.Get("ProductStuckTransmit")));
                Assert.True(stuck.IsChecked);
                Assert.Equal(!readOnly, stuck.IsEnabled);
                window.Close();
            }
            catch (Exception exception) { failure = exception; }
            finally { UiText.ApplyLanguage("system"); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }

    private static void PumpUntil(Func<bool> done)
    {
        if (done()) return;
        DispatcherFrame frame = new();
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (done() || DateTime.UtcNow >= deadline) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.True(done());
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (T descendant in Find<T>(child)) yield return descendant;
        }
    }

    private sealed class RoomHandler(bool unavailable) : HttpMessageHandler
    {
        public bool Unavailable { get; set; } = unavailable;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(Unavailable ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("/faults", StringComparison.Ordinal)
                ? JsonContent.Create(new TrainingHardwareFaults(false, false, StuckTransmit: true))
                : JsonContent.Create(new TrainingRoomStatus("Synthetic room", 8000, 0.004, 0, new(0.004, 0.5, 0.85)))
            });
    }
}
