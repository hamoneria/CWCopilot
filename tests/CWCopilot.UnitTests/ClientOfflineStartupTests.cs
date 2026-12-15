using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class ClientOfflineStartupTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DelayedOperatorDisplayCatchesUpWithPhysicalStateInTraining(bool interrupt) => RunSta(async () =>
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-dispatcher-" + Guid.NewGuid().ToString("N"));
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(35));
        CancellationToken token = deadline.Token;
        const string key = "synthetic-ui-stall-verification-credential";
        const string text = "CQ CQ DE XX0TEST K";
        Uri loopback = new("http://127.0.0.1:0");
        try
        {
            await new OperatorProfileStore(Path.Combine(root, "settings", "operator.json")).SaveAsync(new("XX0TEST"), token);
            await using var server = await AgentHostApplication.CreateAsync([], new(root, root, true),
                new AgentOptions(loopback) { AccessToken = key, AutomaticTxCapabilityEnabled = true },
                new("synthetic-station", loopback, key, true));
            await server.StartAsync(token);
            try
            {
                using HttpClient http = new();
                using HttpClient events = new() { Timeout = Timeout.InfiniteTimeSpan };
                Uri origin = new(server.Urls.Single());
                AgentApiClient operatorApi = new(http, origin, key, "synthetic-operator", events);
                AgentApiClient monitorApi = new(http, origin, key, "synthetic-monitor", events);
                string lease = (await operatorApi.AcquireLeaseAsync(new("operator", 120), token)).LeaseToken;
                await operatorApi.ConnectRadioAsync(lease, token);
                await operatorApi.ConfigureReceiveAsync(lease, new(14_060_000, AgentRadioMode.Cw), token);
                await operatorApi.StartAudioMonitorAsync(lease, token);
                using MainWindowViewModel monitor = new(monitorApi, SynchronizationContext.Current!);
                monitor.SetReadOnlyObserver(true);
                await monitor.InitializeAsync();
                Task<SendCwResponse> send = operatorApi.SendCwAsync(lease,
                    new(text, 24, 14_060_000, 13, AgentProtocol.ManualCwConfirmation), token);
                while (!monitor.IsTransmitLiveActive)
                {
                    await monitor.RefreshStationSessionAsync(token);
                    await Task.Delay(20, token);
                }

                using ManualResetEventSlim radioSettled = new();
                Task stationWork = Task.Run(async () =>
                {
                    try
                    {
                        if (interrupt)
                        {
                            Assert.True((await operatorApi.StopAsync(token)).Accepted);
                            try { await send; }
                            catch (HttpRequestException) { }
                        }
                        else Assert.True((await send).RadioStateRestored);
                        Assert.False((await operatorApi.GetStatusAsync(token)).Radio.IsTransmitting);
                        while ((await operatorApi.GetStationSessionAsync(token)).TransmitStartedAtUtc is not null)
                            await Task.Delay(20, token);
                    }
                    finally { radioSettled.Set(); }
                }, token);
                // Пока поток окна занят, возврат трансивера в приём контролирует сама станция.
                using (Dispatcher.CurrentDispatcher.DisableProcessing()) radioSettled.Wait(token);
                await stationWork;
                await monitor.RefreshStationSessionAsync(token);
                Assert.False(monitor.IsTransmitLiveActive);
                Assert.Equal(UiText.Get(interrupt ? "TXSTOPPEDCATConfirmedReturnToRX" : "TXCOMPLETECATConfirmedReturnToRX"),
                    monitor.TransmitLiveState);
                var session = await monitorApi.GetStationSessionAsync(token);
                Assert.Equal(!interrupt, Assert.Single(session.History, entry => !entry.IsReceived && entry.Text == text).Confirmed);
            }
            finally { await server.StopAsync(); }
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    });

    [Fact]
    public void RetryCompletesInitializationAfterHandshakeAndLocalSettingsFailure() => RunSta(async () =>
    {
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-init-retry-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string notifications = Path.Combine(root, "notifications.json");
        await File.WriteAllTextAsync(notifications, "{broken");
        int resolved = 0;
        bool connected = false;
        using MainWindow window = new(new(new Uri("http://127.0.0.1:1"), null, true), true,
            (configuration, _) =>
            {
                resolved++;
                return Task.FromResult(configuration with { ServerId = "synthetic-retry" });
            }, _ => connected = true);
        var field = typeof(MainWindow).GetField("_notificationSettingsStore",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        ((IDisposable)field.GetValue(window)!).Dispose();
        field.SetValue(window, new CWCopilot.Storage.Notifications.NotificationSettingsStore(notifications));
        try
        {
            await window.ConnectStartupAsync();
            Assert.False(connected);
            Assert.Equal(1, resolved);
            await File.WriteAllTextAsync(notifications, "{}");
            await window.ConnectStartupAsync();
            Assert.True(connected);
            Assert.Equal(1, resolved);
        }
        finally { window.Dispose(); Directory.Delete(root, true); }
    });
    [Theory]
    [InlineData("ru")]
    [InlineData("en")]
    [InlineData("de")]
    public void OpenWithoutServerThenConnectToTheSameAddress(string language) => RunSta(async () =>
    {
        UiText.ApplyLanguage(language);
        string root = Path.Combine(Path.GetTempPath(), "cwcopilot-offline-" + Guid.NewGuid().ToString("N"));
        using TcpListener reservation = new(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        const string token = "synthetic-offline-client-token-000000000000000";
        Uri address = new($"http://127.0.0.1:{port}");
        var server = await AgentHostApplication.CreateAsync([], new(root, root, true),
            new AgentOptions(address) { AccessToken = token },
            new("synthetic-offline", address, token, true));
        DesktopStartupConfiguration configuration = new(address, token, true,
            StationProfileId: "synthetic-client", StationProfileName: "Synthetic client");
        DesktopStartupConfiguration? connected = null;
        int attempts = 0;
        using MainWindow window = new(configuration, true, async (value, cancellation) =>
        {
            attempts++;
            return await DesktopStartupCoordinator.ResolveActiveStationAsync(value, cancellation);
        }, value => connected = value);
        try
        {
            window.Show();
            Button button = (Button)window.FindName("ClientConnectButton");
            TextBlock status = (TextBlock)window.FindName("ClientConnectionStatus");
            await WaitUntilAsync(() => attempts == 1 && button.IsEnabled);
            Assert.True(window.IsVisible);
            Assert.Equal(UiText.Get("ClientOfflineHelp"), status.Text);
            Assert.Contains("RustDesk", status.Text, StringComparison.Ordinal);
            Assert.True(((Grid)window.FindName("OperatorWorkspace")).IsVisible);
            Assert.True(((FrameworkElement)window.FindName("TrafficList")).IsVisible);
            MainWindowViewModel viewModel = Assert.IsType<MainWindowViewModel>(window.DataContext);
            Assert.False(viewModel.TakeControlCommand.CanExecute(null));
            Assert.False(viewModel.SendCwCommand.CanExecute(null));
            Assert.False(((Button)window.FindName("EmergencyStopButton")).IsEnabled);
            viewModel.TransmitText = "XX1TEST DE XX0TEST K";
            Assert.Null(connected);

            await server.StartAsync();
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitUntilAsync(() => connected is not null);
            Assert.Equal(2, attempts);
            Assert.Equal(address, connected!.AgentUri);
            Assert.True(connected.IsTraining);
            Assert.False(string.IsNullOrWhiteSpace(connected.ServerId));
            Assert.Equal("synthetic-client", connected.StationProfileId);
            Assert.True(window.IsVisible);
            Assert.Same(viewModel, window.DataContext);
            Assert.True(viewModel.IsAgentOnline);
            Assert.Equal("XX1TEST DE XX0TEST K", viewModel.TransmitText);
        }
        finally
        {
            window.Close();
            await WaitUntilAsync(() => !window.IsVisible);
            await server.StopAsync();
            await server.DisposeAsync();
            Directory.Delete(root, true);
            UiText.UseCurrentCultureForTests();
        }
    });

    [Fact]
    public void WrongPasswordIsExplainedWithoutOpeningAnotherSettingsWindow() => RunSta(async () =>
    {
        UiText.ApplyLanguage("ru");
        using MainWindow window = new(new(new Uri("http://127.0.0.1:1"), null, true), true,
            (_, _) => throw new HttpRequestException("synthetic rejection", null, HttpStatusCode.Unauthorized));
        try
        {
            await window.ConnectStartupAsync();
            Assert.Equal(UiText.Get("ClientTunnelAccessHelp"), ((TextBlock)window.FindName("ClientConnectionStatus")).Text);
            Assert.True(((Button)window.FindName("ClientConnectButton")).IsEnabled);
        }
        finally { window.Close(); UiText.UseCurrentCultureForTests(); }
    });

    [Fact]
    public void ClosingCancelsConnectionAndNeverOpensTheOperatorPanel() => RunSta(async () =>
    {
        bool started = false;
        bool cancelled = false;
        bool connected = false;
        using MainWindow window = new(new(new Uri("http://127.0.0.1:1"), null, true), true,
            async (configuration, cancellation) =>
            {
                started = true;
                try { await Task.Delay(Timeout.Infinite, cancellation); }
                catch (OperationCanceledException) { cancelled = true; throw; }
                return configuration;
            }, _ => connected = true);
        window.Show();
        await WaitUntilAsync(() => started);
        window.Close();
        await WaitUntilAsync(() => !window.IsVisible);
        Assert.True(cancelled);
        Assert.False(connected);
    });

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.True(condition());
    }

    private static void RunSta(Func<Task> action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(new Action(async () =>
            {
                try { await action(); }
                catch (Exception exception) { failure = exception; }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            }));
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        Assert.Null(failure);
    }
}
