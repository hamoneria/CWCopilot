using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Operators;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

internal sealed class TrainingRoomWindow : Window, IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly CancellationToken _lifetimeToken;
    private bool _disposed;
    private readonly Button _refresh = new()
    {
        Content = UiText.Get("Refresh"),
        Visibility = Visibility.Collapsed,
        Margin = new Thickness(12, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _status = new() { Name = "TrainingStatus", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSlateGray };
    public TrainingRoomWindow(IAgentApiClient agent, bool readOnlyStation = false, bool? isTrainingStation = null,
        LaunchProfile? launchProfile = null)
    {
        _lifetimeToken = _lifetime.Token;
        Closed += (_, _) => Dispose();
        Title = UiText.Get("ProductTrainingRoom"); Width = 580; Height = 600; MinWidth = 440; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CWCopilot.Desktop;component/Themes/OperatorTheme.xaml", UriKind.Relative)
        });
        Background = new SolidColorBrush(Color.FromRgb(11, 16, 22)); Foreground = Brushes.White;
        StackPanel panel = new() { Margin = new Thickness(22) };
        panel.Children.Add(new TextBlock { Text = UiText.Get("ProductTrainingHeading"), FontSize = 23, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(new TextBlock
        {
            Text = UiText.Get("ProductTrainingExplanation"),
            Margin = new Thickness(0, 12, 0, 14),
            TextWrapping = TextWrapping.Wrap
        });
        Button profiles = new() { Content = UiText.Get("ProductCreateOrJoin"), Padding = new Thickness(12) };
        profiles.Click += (_, _) =>
        {
            LaunchProfilesWindow picker = new(ProductLaunchContext.Store) { Owner = this };
            if (picker.ShowDialog() == true && picker.SelectedProfile is { } profile)
                ProductLaunchContext.StartProfile(profile).Dispose();
        };
        panel.Children.Add(profiles);
        LaunchProfile? current = launchProfile ?? ProductLaunchContext.Profile;
        if (current is not null && (isTrainingStation ?? current.Training) && agent is IAgentTrainingClient training)
        {
            _status.Text = UiText.Get("Loading");
            Button second = new() { Content = UiText.Get("ProductSecondStation"), Padding = new Thickness(12), Margin = new Thickness(0, 10, 0, 0), IsEnabled = !readOnlyStation && current.Role != LaunchRole.Client };
            second.Click += async (_, _) =>
            {
                second.IsEnabled = false;
                try { await CreateSecondStationAsync(current).ConfigureAwait(true); _status.Text = UiText.Get("ProductSecondStationOpening"); }
                catch (Exception exception) when (exception is IOException or InvalidOperationException or
                    UnauthorizedAccessException or ArgumentException or System.ComponentModel.Win32Exception)
                { _status.Text = UiText.DescribeFailure(exception); }
                finally { second.IsEnabled = true; }
            };
            panel.Children.Add(second);
            panel.Children.Add(new TextBlock { Text = UiText.Get("ProductConditions"), FontSize = 17, Margin = new Thickness(0, 18, 0, 8) });
            ComboBox conditions = new() { ItemsSource = new[] { UiText.Get("ProductCleanSignal"), UiText.Get("ProductNoisySignal"), UiText.Get("ProductFading") }, SelectedIndex = 0, Padding = new Thickness(8), IsEnabled = !readOnlyStation };
            panel.Children.Add(conditions);
            Button apply = new() { Content = UiText.Get("ProductApplyConditions"), Padding = new Thickness(10), Margin = new Thickness(0, 8, 0, 0), IsEnabled = current.HostsTrainingRoom && !readOnlyStation };
            apply.Click += async (_, _) =>
            {
                TrainingConditions value = conditions.SelectedIndex switch
                {
                    1 => new(0.12, 0.5, 0),
                    2 => new(0.004, 0.5, 0.85),
                    _ => new()
                };
                await ExecuteAsync(() => training.ConfigureTrainingConditionsAsync(value, _lifetimeToken)).ConfigureAwait(true);
            };
            panel.Children.Add(apply);
            panel.Children.Add(new TextBlock { Text = UiText.Get("TrainingExercises"), FontSize = 17, Margin = new Thickness(0, 18, 0, 8) });
            panel.Children.Add(new TextBlock
            {
                Text = UiText.Get("TrainingExercisesExplanation"),
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.LightSlateGray,
                Margin = new Thickness(0, 0, 0, 8)
            });
            ComboBox exercise = new()
            {
                ItemsSource = new[] { UiText.Get("ProductCleanSignal"), UiText.Get("ProductFading"),
                    UiText.Get("TrainingTwoSignals"), UiText.Get("TrainingDriftingHand"), UiText.Get("TrainingImpulses") },
                SelectedIndex = 0,
                Padding = new Thickness(8)
            };
            panel.Children.Add(exercise);
            StackPanel parameters = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            TextBox speed = new() { Text = "20", Width = 65, Padding = new Thickness(8), ToolTip = "WPM: 8–40" };
            TextBox seed = new() { Text = "1", Width = 80, Padding = new Thickness(8), ToolTip = UiText.Get("TrainingSeed") };
            parameters.Children.Add(new TextBlock { Text = "WPM", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
            parameters.Children.Add(speed);
            parameters.Children.Add(new TextBlock { Text = UiText.Get("TrainingSeed"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) });
            parameters.Children.Add(seed);
            panel.Children.Add(parameters);
            Button play = new()
            {
                Content = UiText.Get("TrainingPlay"),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 8, 0, 0),
                IsEnabled = current.HostsTrainingRoom && !readOnlyStation
            };
            play.Click += async (_, _) =>
            {
                if (!int.TryParse(speed.Text, out int wpm) || wpm is < 8 or > 40 || !int.TryParse(seed.Text, out int exerciseSeed))
                { _status.Text = UiText.Get("TrainingInvalidParameters"); return; }
                play.IsEnabled = false;
                try
                {
                    AgentStatusResponse station = await agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true);
                    string[] ids = ["clean", "fading", "two-signals", "drifting-hand", "impulses"];
                    TrainingScenarioReceipt receipt = await training.StartTrainingScenarioAsync(
                        new TrainingScenarioRequest(ids[exercise.SelectedIndex], station.Radio.FrequencyHz ?? 14_060_000, exerciseSeed, wpm), _lifetimeToken).ConfigureAwait(true);
                    _status.Text = UiText.Format("TrainingPlaying", receipt.DurationSeconds,
                        string.Join(" / ", receipt.ExpectedMessages));
                }
                catch (Exception exception) when (IsTrainingError(exception))
                { _status.Text = UiText.Get("ProductConditionsFailed"); }
                finally { play.IsEnabled = true; }
            };
            panel.Children.Add(play);
            Button stopExercise = new()
            {
                Content = UiText.Get("TrainingStop"),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 8, 0, 0),
                IsEnabled = current.HostsTrainingRoom && !readOnlyStation
            };
            stopExercise.Click += async (_, _) =>
            {
                try
                {
                    await training.StopTrainingScenarioAsync(_lifetimeToken).ConfigureAwait(true);
                    _status.Text = UiText.Get("TrainingStopped");
                }
                catch (Exception exception) when (IsTrainingError(exception))
                { _status.Text = UiText.Get("ProductConditionsFailed"); }
            };
            panel.Children.Add(stopExercise);
            Button replay = new()
            {
                Content = UiText.Get("TrainingReplayWave"),
                Padding = new Thickness(10),
                Margin = new Thickness(0, 8, 0, 0),
                IsEnabled = current.HostsTrainingRoom && !readOnlyStation
            };
            replay.Click += async (_, _) =>
            {
                Microsoft.Win32.OpenFileDialog dialog = new() { Filter = UiText.Get("AudioFileType") };
                if (dialog.ShowDialog(this) != true) return;
                replay.IsEnabled = false;
                try
                {
                    float[] pcm = await Task.Run(() => CWCopilot.Audio.Analysis.WaveFileTrainingReplay.Read(dialog.FileName, _lifetimeToken), _lifetimeToken).ConfigureAwait(true);
                    AgentStatusResponse station = await agent.GetStatusAsync(_lifetimeToken).ConfigureAwait(true);
                    await training.StopTrainingTransmissionAsync("recording-replay", _lifetimeToken).ConfigureAwait(true);
                    await training.StartTrainingTransmissionAsync(
                        new TrainingTransmission("recording-replay", station.Radio.FrequencyHz ?? 14_060_000, pcm), _lifetimeToken).ConfigureAwait(true);
                    _status.Text = UiText.Format("TrainingReplayStarted", pcm.Length / 8000d);
                }
                catch (Exception exception) when (IsTrainingError(exception) || exception is ArgumentException or NotSupportedException)
                { _status.Text = UiText.Get("TrainingReplayFailed"); }
                finally { replay.IsEnabled = true; }
            };
            panel.Children.Add(replay);
            StackPanel faultPanel = new() { IsEnabled = false };
            CheckBox cat = new() { Content = UiText.Get("ProductCatDisconnected"), Foreground = Brushes.White };
            CheckBox audio = new() { Content = UiText.Get("ProductAudioDisconnected"), Foreground = Brushes.White };
            CheckBox delayedCat = new() { Content = UiText.Get("ProductCatDelayed"), Foreground = Brushes.White };
            CheckBox stalledCat = new() { Content = UiText.Get("ProductCatStalledDuringTx"), Foreground = Brushes.White };
            CheckBox stuckTx = new() { Content = UiText.Get("ProductStuckTransmit"), Foreground = Brushes.White };
            async Task RefreshRoomAsync()
            {
                _refresh.IsEnabled = false;
                _status.Text = UiText.Get("Loading");
                try
                {
                    TrainingRoomStatus room = await training.GetTrainingRoomAsync(_lifetimeToken).ConfigureAwait(true);
                    conditions.SelectedIndex = room.Conditions?.Fading >= 0.7 ? 2 : room.NoiseLevel >= 0.05 ? 1 : 0;
                    apply.IsEnabled = !readOnlyStation; play.IsEnabled = !readOnlyStation;
                    stopExercise.IsEnabled = !readOnlyStation; replay.IsEnabled = !readOnlyStation;
                    TrainingHardwareFaults currentFaults = await training.GetTrainingFaultsAsync(_lifetimeToken).ConfigureAwait(true);
                    cat.IsChecked = currentFaults.CatDisconnected;
                    audio.IsChecked = currentFaults.AudioDisconnected;
                    delayedCat.IsChecked = currentFaults.CatResponseDelayMilliseconds > 0;
                    stalledCat.IsChecked = currentFaults.StallCatDuringTransmitStatus;
                    stuckTx.IsChecked = currentFaults.StuckTransmit;
                    faultPanel.IsEnabled = !readOnlyStation;
                    _status.Text = UiText.Get(readOnlyStation ? "ObserverReadOnlyDetail" : "StationConnected");
                }
                catch (Exception exception) when (IsTrainingError(exception))
                {
                    apply.IsEnabled = false; play.IsEnabled = false;
                    stopExercise.IsEnabled = false; replay.IsEnabled = false;
                    faultPanel.IsEnabled = false;
                    _status.Text = UiText.Get("TrainingReadFailed");
                }
                finally { _refresh.IsEnabled = !_disposed; }
            }
            _refresh.Visibility = Visibility.Visible;
            _refresh.Click += async (_, _) => await RefreshRoomAsync().ConfigureAwait(true);
            Loaded += async (_, _) => await RefreshRoomAsync().ConfigureAwait(true);
            Expander faults = new() { Header = UiText.Get("ProductFaultTesting"), Foreground = Brushes.White, Margin = new Thickness(0, 18, 0, 0) };
            faultPanel.Children.Add(cat); faultPanel.Children.Add(audio);
            faultPanel.Children.Add(delayedCat); faultPanel.Children.Add(stalledCat);
            faultPanel.Children.Add(stuckTx);
            Button faultApply = new() { Content = UiText.Get("ProductApplyDevices"), Padding = new Thickness(10), Margin = new Thickness(0, 8, 0, 0), IsEnabled = !readOnlyStation };
            faultApply.Click += async (_, _) => await ExecuteAsync(() => training.ConfigureTrainingFaultsAsync(
                new TrainingHardwareFaults(
                    cat.IsChecked == true,
                    audio.IsChecked == true,
                    delayedCat.IsChecked == true ? 3_000 : 0,
                    stalledCat.IsChecked == true,
                    stuckTx.IsChecked == true), _lifetimeToken)).ConfigureAwait(true);
            faultPanel.Children.Add(faultApply); faults.Content = faultPanel; panel.Children.Add(faults);
        }
        DockPanel layout = new();
        DockPanel statusContent = new();
        DockPanel.SetDock(_refresh, Dock.Right);
        statusContent.Children.Add(_refresh);
        statusContent.Children.Add(_status);
        Border statusPanel = new()
        {
            Background = new SolidColorBrush(Color.FromRgb(25, 41, 58)),
            Padding = new Thickness(14, 10, 14, 10),
            MinHeight = 42,
            Child = statusContent
        };
        DockPanel.SetDock(statusPanel, Dock.Bottom);
        layout.Children.Add(statusPanel);
        layout.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
    }

    private static async Task CreateSecondStationAsync(LaunchProfile current)
    {
        LaunchProfileStore store = ProductLaunchContext.Store;
        LaunchProfileCatalog catalog = store.Load();
        if (FindSecondStation(catalog.Profiles, current) is { } existing)
        {
            ProductLaunchContext.StartProfile(existing).Dispose();
            return;
        }
        int number = catalog.Profiles.Count(p => p.Training);
        LaunchProfile profile = new()
        {
            Name = UiText.Format("ProductTrainingStationNumber", number + 1),
            Training = true,
            Port = LaunchProfilesWindow.FreePort(),
            RoomUrl = current.HostsTrainingRoom ? $"http://127.0.0.1:{current.Port}" : current.RoomUrl,
            RoomCredentialId = current.RoomCredentialId,
            RustDeskCompatibilityRelay = !current.HostsTrainingRoom && current.RustDeskCompatibilityRelay is true,
            AccessMode = current.AccessMode,
            LocalCredentialId = ProductLaunchContext.CreateCredential()
        };
        await new OperatorProfileStore(Path.Combine(ProductLaunchContext.ServerPaths(profile).MachineSettingsDirectory, "operator.json"))
            .SaveAsync(new OperatorProfile($"XX{number}TEST")).ConfigureAwait(true);
        store.Save(catalog with { Profiles = [.. catalog.Profiles, profile] });
        ProductLaunchContext.StartProfile(profile).Dispose();
    }

    internal static LaunchProfile? FindSecondStation(IEnumerable<LaunchProfile> profiles, LaunchProfile current)
    {
        static Uri? RoomAddress(LaunchProfile profile) => profile.HostsTrainingRoom
            ? new Uri($"http://127.0.0.1:{profile.Port}") : Uri.TryCreate(profile.RoomUrl, UriKind.Absolute, out Uri? address) ? address : null;
        Uri? room = RoomAddress(current);
        return room is null ? null : profiles.FirstOrDefault(profile => profile.Id != current.Id && profile.Training &&
            profile.Role == LaunchRole.Local && !profile.MonitorOnly && RoomAddress(profile) == room);
    }

    private async Task ExecuteAsync(Func<Task> operation)
    {
        try
        {
            await operation().ConfigureAwait(true);
            _status.Text = UiText.Get("ProductConditionsApplied");
        }
        catch (Exception exception) when (IsTrainingError(exception))
        { _status.Text = UiText.Get("ProductConditionsFailed"); }
    }

    private static bool IsTrainingError(Exception exception) => exception is HttpRequestException or
        OperationCanceledException or IOException or System.Text.Json.JsonException;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

}
