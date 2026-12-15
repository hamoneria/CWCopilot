using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.Notifications;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Runtime.Notifications;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Notifications;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

public partial class MainWindow : Window, IDisposable
{
    private readonly HttpClient _httpClient = new();
    private readonly HttpClient _eventHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    private readonly HttpClient _notificationHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(15)
    };
    private readonly IAgentApiClient _agentClient;
    private DesktopOperatingPreferencesStore _operatingPreferencesStore;
    private readonly PendingSessionDraftStore _pendingSessionDraftStore;
    private readonly DesktopCwStylePreferencesStore _cwStylePreferencesStore;
    private readonly NotificationSettingsStore _notificationSettingsStore;
    private readonly DesktopWindowPlacementStore _windowPlacementStore;
    private readonly NotificationDispatcher _notificationDispatcher;
    private readonly CancellationTokenSource _notificationLifetime = new();
    private readonly CancellationToken _notificationToken;
    private readonly NotificationDigestAccumulator _notificationDigest = new();
    private readonly NotificationDigestSchedule _notificationDigestSchedule = new();
    private readonly StreamWriter? _diagnosticLog;
    private readonly MainWindowViewModel _viewModel;
    private TrainingRoomWindow? _trainingRoom;
    private AutomationPolicyWindow? _automationPolicy;
    private bool _readOnlyStation;
    private bool _closeApproved;
    private LaunchProfile? _launchAfterClose;
    private bool _trafficFollowNewest = true;
    private bool _trafficScrollPending;
    private bool _timelineScrollPending;
    private bool _timelineFollowNewest = true;
    private bool _restartAfterClose;
    private bool _isClosing;
    private bool _disposed;
    private readonly bool _newTrainingPreferences;
    private readonly DispatcherTimer _operatorActivityTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private bool _operatorActivityBusy;
    private NotificationSettings _notificationSettings = new();
    private Task? _startupTask;
    private Task? _notificationDigestTask;
    private DesktopStartupConfiguration? _pendingConnection;
    private DesktopStartupConfiguration? _resolvedConnection;
    private bool _windowInitialized;
    private readonly Func<DesktopStartupConfiguration, CancellationToken, Task<DesktopStartupConfiguration>> _connectionResolver;
    private readonly Action<DesktopStartupConfiguration>? _connectedCallback;
    private bool _connecting;

    private void OnOpenBrowserClick(object sender, RoutedEventArgs e)
    {
        // Фактический endpoint уже содержит встроенный RustDesk relay, если он выбран.
        if (_httpClient.BaseAddress is not { } address) return;
        Uri panel = new(address, _readOnlyStation ? "operator/?monitor=1" : "operator/");
        try { Process.Start(new ProcessStartInfo(panel.AbsoluteUri) { UseShellExecute = true }); }
        catch (Win32Exception) { MessageBox.Show(this, UiText.Get("ServerBrowserUnavailable"), "CWCopilot", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    public MainWindow() : this(DesktopStartupConfiguration.FromEnvironment())
    {
    }

    internal MainWindow(DesktopStartupConfiguration startup, bool connectBeforeInitialize = false,
        Func<DesktopStartupConfiguration, CancellationToken, Task<DesktopStartupConfiguration>>? connectionResolver = null,
        Action<DesktopStartupConfiguration>? connectedCallback = null)
    {
        _pendingConnection = connectBeforeInitialize ? startup : null;
        _connectionResolver = connectionResolver ?? DesktopStartupCoordinator.ResolveActiveStationAsync;
        _connectedCallback = connectedCallback;
        _notificationToken = _notificationLifetime.Token;
        _diagnosticLog = TryCreateDiagnosticLog();
        InitializeComponent();
        ArgumentNullException.ThrowIfNull(startup);
        Uri agentUri = startup.AgentUri;
        string? accessToken = startup.AccessToken;
        bool remoteAgent = startup.RemoteAgent;
        AgentTransportText.Text = BuildStationFooter(startup);
        string clientInstance =
            $"desktop-{DesktopInstanceContext.InstanceName}-" +
            Guid.NewGuid().ToString("N")[..6];
        string ownerRole = UiText.Get(remoteAgent ? "OwnerRemote" : "OwnerAtStation");
        string controlClientName = $"{ownerRole} · {clientInstance[^6..].ToUpperInvariant()}";
        _agentClient = new AgentApiClient(
            _httpClient,
            agentUri,
            accessToken,
            clientInstance,
            _eventHttpClient);
        Title = DesktopInstanceContext.BuildWindowTitle();
        CWCopilotDataPaths dataPaths =
            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory);
        AudioMonitorActions.Configure(_agentClient, Path.Combine(dataPaths.UserRoot, "recordings"));
        _windowPlacementStore = new DesktopWindowPlacementStore(
            Path.Combine(dataPaths.UserSettingsDirectory, "window-placement.json"));
        string stationPreferenceKey = DesktopStationPreferenceIdentity.BuildKey(
            $"{startup.ServerId ?? startup.StationProfileId}|{startup.AgentStationProfileId}");
        string operatingPreferencesPath = Path.Combine(
            ProductLaunchContext.Enabled ? Path.Combine(ProductLaunchContext.Root, "preferences") : dataPaths.UserSettingsDirectory,
            $"operating-{stationPreferenceKey}.json");
        _newTrainingPreferences = startup.IsTraining && !File.Exists(operatingPreferencesPath);
        string formerNodePreferencesPath = Path.Combine(
            dataPaths.UserSettingsDirectory,
            $"operating-{DesktopStationPreferenceIdentity.BuildKey(startup.StationProfileId)}.json");
        if (!connectBeforeInitialize) DesktopStationPreferenceIdentity.TryMigratePreferences(
            formerNodePreferencesPath,
            operatingPreferencesPath,
            WriteDiagnosticLog);
        if (!connectBeforeInitialize && !ProductLaunchContext.Enabled && startup.StationProfileId.Equals("default", StringComparison.OrdinalIgnoreCase))
        {
            DesktopStationPreferenceIdentity.TryMigrateLegacyEndpointPreferences(
                dataPaths.UserSettingsDirectory,
                operatingPreferencesPath,
                WriteDiagnosticLog);
        }
        _operatingPreferencesStore = new DesktopOperatingPreferencesStore(
            operatingPreferencesPath);
        _pendingSessionDraftStore = new(Path.Combine(dataPaths.UserSettingsDirectory, "pending-cw-drafts.json"));
        _cwStylePreferencesStore = new DesktopCwStylePreferencesStore(
            DesktopCwStylePreferencesStore.ResolveFilePath(dataPaths.UserSettingsDirectory,
                ProductLaunchContext.Enabled ? Path.Combine(ProductLaunchContext.Root, "settings") : null));
        _notificationSettingsStore = new NotificationSettingsStore(
            Path.Combine(dataPaths.UserSettingsDirectory, "notifications.json"));
        _notificationDispatcher = new NotificationDispatcher(
            _notificationHttpClient,
            new WindowsCredentialManagerStore(
                DesktopInstanceContext.CredentialPrefix("Notifications")));
        _viewModel = new MainWindowViewModel(
            _agentClient,
            diagnosticLog: WriteDiagnosticLog,
            confirmCqRobotArm: ConfirmCqRobotArm,
            confirmAiRobotArm: ConfirmAiRobotArm,
            remoteAgent: remoteAgent,
            controlClientName: controlClientName,
            confirmControlHandoff: ConfirmControlHandoff,
            operatingPreferencesStore: _operatingPreferencesStore,
            cwStylePreferencesStore: _cwStylePreferencesStore,
            confirmSessionRecovery: () => MessageBox.Show(this,
                UiText.Get("ServerSessionRecoveryConfirm"), UiText.Get("ServerSessionRecovering"),
                MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK,
            pendingSessionDraftStore: _pendingSessionDraftStore);
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnMonitoringStateChanged;
        AudioMonitorActions.SetReceiveState(false);
        ClientConnectionProfile.Text = startup.StationProfileName;
        ClientConnectionAddress.Text = (startup.DisplayAgentUri ?? startup.AgentUri).AbsoluteUri;
        if (connectBeforeInitialize)
        {
            ClientConnectionStatus.Text = UiText.Get("ClientOfflineHelp");
            _viewModel.ShowPendingConnection(false, ClientConnectionStatus.Text);
        }
        _operatorActivityTimer.Tick += OnOperatorActivityTick;
        _readOnlyStation = startup.ReadOnlyObserver || ProductLaunchContext.Profile?.MonitorOnly == true;
        _viewModel.SetReadOnlyObserver(_readOnlyStation);
        if (_readOnlyStation)
        {
            TakeControlButton.Visibility = Visibility.Collapsed;
            ReleaseControlButton.Visibility = Visibility.Collapsed;
            EmergencyStopButton.Visibility = Visibility.Collapsed;
        }
        if (ProductLaunchContext.Enabled)
        {
            ConnectionProfilesButton.Content = UiText.Get("ProductLaunchProfile");
            Title = $"CWCopilot · {ProductLaunchContext.Profile?.Name}" + (startup.IsTraining ? UiText.Get("ProductTrainingTitleSuffix") : "");
            AgentTransportText.Text = BuildStationFooter(startup, ProductLaunchContext.Profile?.Name, _readOnlyStation);
            Button trainingMenu = new() { Content = UiText.Get("ProductTrainingRoom"), Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(8, 0, 0, 0) };
            trainingMenu.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(MainWindowViewModel.IsAgentOnline)));
            trainingMenu.Click += (_, _) => OpenTrainingRoom();
            SecondaryNavigationPanel.Children.Add(trainingMenu);
            if (ProductLaunchContext.Profile?.MonitorOnly == true || startup.ReadOnlyObserver)
            {
                _readOnlyStation = true;
                _viewModel.SetReadOnlyObserver(true);
                TakeControlButton.Visibility = Visibility.Collapsed;
                ReleaseControlButton.Visibility = Visibility.Collapsed;
                EmergencyStopButton.Visibility = Visibility.Collapsed;
                Title += UiText.Get("ProductMonitorTitleSuffix");
            }
        }
        _viewModel.TrafficMessages.CollectionChanged += OnTrafficCollectionChanged;
        _viewModel.Timeline.CollectionChanged += OnTimelineCollectionChanged;
        _viewModel.QsoTimelineRows.CollectionChanged += OnQsoRowsChanged;
        _viewModel.AgentEventReceived += OnAgentEventReceived;
        _viewModel.AgentConnectionLost += OnAgentConnectionLost;
        _viewModel.QsoStarted += OnQsoStarted;
        Loaded += OnLoaded;
        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        Closed += OnClosed;
        UiLocalizer.Attach(this);
        WriteDiagnosticLog(
            $"CWCopilot Desktop started; Agent transport=" +
            $"{(remoteAgent ? "remote-network" : "local")}. ");
    }

    private bool ConfirmControlHandoff(OperatorHandoffSummary handoff) =>
        MessageBox.Show(
            this,
            UiText.Format("ConfirmControlHandoffBody", UiText.DescribeClientName(handoff.RequesterClientName)),
            UiText.Get("ConfirmControlHandoffTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question,
            MessageBoxResult.No) == MessageBoxResult.Yes;

    private async void OnLoaded(object sender, RoutedEventArgs eventArgs)
    {
        if (_disposed || _isClosing)
        {
            return;
        }

        _startupTask ??= _pendingConnection is null ? InitializeWindowAsync() : ConnectStartupAsync();
        try
        {
            await _startupTask.ConfigureAwait(true);
            if (!_disposed && !_isClosing && ProductLaunchContext.OpenHardwareSettings)
                await ShowSettingsAsync(SettingsSection.Hardware).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (_isClosing || _disposed)
        {
            // Closing while startup is awaiting I/O is an expected lifecycle transition.
        }
    }

    private async void OnClientConnectClick(object sender, RoutedEventArgs eventArgs)
    {
        if (_connecting || _disposed || _isClosing) return;
        if (_pendingConnection is not null || !_windowInitialized) await ConnectStartupAsync().ConfigureAwait(true);
        else await _viewModel.RefreshAsync().ConfigureAwait(true);
    }

    internal async Task ConnectStartupAsync()
    {
        if ((_pendingConnection is null && _resolvedConnection is null) || _connecting || _disposed || _isClosing) return;
        _connecting = true;
        ClientConnectButton.IsEnabled = false;
        ClientEditConnectionButton.IsEnabled = false;
        ClientConnectionProgress.Visibility = Visibility.Visible;
        ClientConnectionStatus.Text = UiText.Get("ClientConnectingHelp");
        _viewModel.ShowPendingConnection(true, ClientConnectionStatus.Text);
        WriteDiagnosticLog("Client connection attempt started; RustDesk compatibility=" +
            ((_pendingConnection ?? _resolvedConnection)?.DisplayAgentUri is not null));
        try
        {
            await _viewModel.LoadConnectionDraftAsync().ConfigureAwait(true);
            DesktopStartupConfiguration resolved = _resolvedConnection ?? await _connectionResolver(
                _pendingConnection!, _notificationToken).ConfigureAwait(true);
            if (_disposed || _isClosing || _notificationToken.IsCancellationRequested) return;
            if (_resolvedConnection is null)
            {
                CWCopilotDataPaths paths = DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory);
                string key = DesktopStationPreferenceIdentity.BuildKey(
                    $"{resolved.ServerId ?? resolved.StationProfileId}|{resolved.AgentStationProfileId}");
                DesktopOperatingPreferencesStore store = new(Path.Combine(
                    ProductLaunchContext.Enabled ? Path.Combine(ProductLaunchContext.Root, "preferences") : paths.UserSettingsDirectory,
                    $"operating-{key}.json"));
                _viewModel.PrepareConnectedPreferences(store);
                _operatingPreferencesStore.Dispose();
                _operatingPreferencesStore = store;
                _pendingConnection = null;
                _resolvedConnection = resolved;
                AgentTransportText.Text = BuildStationFooter(resolved, ProductLaunchContext.Profile?.Name, _readOnlyStation);
                if (resolved.IsTraining && !Title.Contains(UiText.Get("ProductTrainingTitleSuffix"), StringComparison.Ordinal))
                    Title += UiText.Get("ProductTrainingTitleSuffix");
                if (resolved.ReadOnlyObserver)
                {
                    _readOnlyStation = true;
                    _viewModel.SetReadOnlyObserver(true);
                    TakeControlButton.Visibility = Visibility.Collapsed;
                    ReleaseControlButton.Visibility = Visibility.Collapsed;
                    EmergencyStopButton.Visibility = Visibility.Collapsed;
                }
            }
            await InitializeWindowAsync().ConfigureAwait(true);
            WriteDiagnosticLog("Client connection handshake completed.");
            ClientConnectionStatus.Text = UiText.Get("ClientOfflineHelp");
            _connectedCallback?.Invoke(resolved);
        }
        catch (OperationCanceledException) when (_notificationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is HttpRequestException or
            OperationCanceledException or IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            WriteDiagnosticLog($"Client connection failed: {exception.GetType().Name}; " +
                $"HTTP status={(exception as HttpRequestException)?.StatusCode}; " +
                $"HTTP error={(exception as HttpRequestException)?.HttpRequestError}.");
            if (!_disposed && !_isClosing)
            {
                ClientConnectionStatus.Text = _resolvedConnection is not null && exception is not HttpRequestException
                    ? UiText.Get("ClientInitializationHelp")
                    : exception is HttpRequestException
                    { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden }
                    ? UiText.Get("ClientTunnelAccessHelp")
                    : exception is InvalidDataException or System.Text.Json.JsonException ||
                      exception is HttpRequestException { HttpRequestError: HttpRequestError.InvalidResponse }
                    ? UiText.Get("ClientInvalidHttpHelp") : UiText.Get("ClientOfflineHelp");
                _viewModel.ShowPendingConnection(false, ClientConnectionStatus.Text);
            }
        }
        finally
        {
            _connecting = false;
            if (!_disposed)
            {
                ClientConnectButton.IsEnabled = true;
                ClientEditConnectionButton.IsEnabled = true;
                ClientConnectionProgress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void OpenTrainingRoom()
    {
        if (_trainingRoom is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        TrainingRoomWindow window = new(_agentClient, _readOnlyStation, _viewModel.IsTrainingStation) { Owner = this };
        _trainingRoom = window;
        window.Closed += (_, _) => _trainingRoom = null;
        window.Show();
    }

    private async Task InitializeWindowAsync()
    {
        if (_windowInitialized) return;
        _notificationSettings = await _notificationSettingsStore
            .LoadAsync(_notificationToken)
            .ConfigureAwait(true);
        if (_notificationToken.IsCancellationRequested || _isClosing || _disposed)
        {
            return;
        }

        ResetNotificationDigestDeadline();
        _notificationDigestTask ??= RunNotificationDigestAsync(_notificationToken);
        await _viewModel.InitializeAsync().ConfigureAwait(true);
        if (ProductLaunchContext.Enabled) _operatorActivityTimer.Start();
        if (ProductLaunchContext.Profile is { Training: true, MonitorOnly: false, Role: not LaunchRole.Client })
            await _viewModel.OpenTrainingReceptionAsync(_newTrainingPreferences).ConfigureAwait(true);
        _windowInitialized = true;
    }

    private void OnSourceInitialized(object? sender, EventArgs eventArgs)
    {
        DesktopWindowPlacement? saved = _windowPlacementStore.Load();
        if (saved is null)
        {
            return;
        }

        DesktopWindowPlacement placement = DesktopWindowPlacementPolicy.Clamp(
            saved,
            DesktopWindowWorkArea.Get(this),
            MinWidth,
            MinHeight,
            Width,
            Height);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = placement.Left;
        Top = placement.Top;
        Width = placement.Width;
        Height = placement.Height;
        if (placement.Maximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    private async void OnSettingsClick(object sender, RoutedEventArgs eventArgs) =>
        await ShowSettingsAsync().ConfigureAwait(true);

    private async void OnAiSettingsClick(object sender, RoutedEventArgs eventArgs) =>
        await ShowSettingsAsync(SettingsSection.Ai).ConfigureAwait(true);

    private void OnConnectionProfilesClick(object sender, RoutedEventArgs eventArgs)
    {
        if (ProductLaunchContext.Enabled)
        {
            LaunchProfilesWindow profiles = new(ProductLaunchContext.Store, ProductLaunchContext.Profile?.Id) { Owner = this };
            if (profiles.ShowDialog() == true && profiles.SelectedProfile is { } selected)
            {
                _launchAfterClose = selected;
                Close();
            }
            return;
        }
        ConnectionSettingsWindow window = new(AppContext.BaseDirectory)
        {
            Owner = this
        };
        if (window.ShowDialog() != true)
        {
            return;
        }

        _restartAfterClose = true;
        Close();
    }

    private void OnStationProfilesClick(object sender, RoutedEventArgs eventArgs)
    {
        StationProfilesWindow window = new(_agentClient, _viewModel.ControlLeaseToken, _viewModel.IsTrainingStation)
        {
            Owner = this
        };
        if (window.ShowDialog() != true)
        {
            return;
        }

        _restartAfterClose = true;
        Close();
    }

    private void OnAutomationPolicyClick(object sender, RoutedEventArgs eventArgs)
    {
        if (_automationPolicy is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        if (_viewModel.StationPolicySnapshot is null) return;
        AutomationPolicyWindow window = new(_viewModel) { Owner = this };
        _automationPolicy = window;
        window.Closed += (_, _) => _automationPolicy = null;
        window.Show();
    }

    private async void OnCwStyleSettingsClick(object sender, RoutedEventArgs eventArgs) =>
        await ShowSettingsAsync(SettingsSection.CwStyle).ConfigureAwait(true);

    private enum SettingsSection { General, CwStyle, Hardware, Ai }

    private async Task ShowSettingsAsync(SettingsSection section = SettingsSection.General)
    {
        SettingsWindow window = new(
            _agentClient,
            WriteDiagnosticLog,
            _viewModel.ControlLeaseToken,
            _cwStylePreferencesStore,
            _operatingPreferencesStore,
            section == SettingsSection.CwStyle,
            section == SettingsSection.Hardware,
            _readOnlyStation)
        {
            Owner = this
        };
        if (section == SettingsSection.Ai) window.AiSettingsTab.IsSelected = true;
        bool saved = window.ShowDialog() == true;
        if (window.RequestedLaunchProfile is { } selectedProfile)
        {
            _launchAfterClose = selectedProfile;
            Close();
            return;
        }
        if (window.NotificationSettingsChanged)
        {
            _notificationSettings = await _notificationSettingsStore.LoadAsync()
                .ConfigureAwait(true);
            ResetNotificationDigestDeadline();
        }
        if (saved)
        {
            if (window.LanguageChanged)
            {
                _restartAfterClose = true;
                Close();
                return;
            }

            await _viewModel.RefreshAsync().ConfigureAwait(true);
            await _viewModel.ReloadAiConfigurationAsync().ConfigureAwait(true);
            await _viewModel.ReloadCwStylePreferencesAsync().ConfigureAwait(true);
            await _viewModel.ReloadOperatingPreferencesAsync().ConfigureAwait(true);
            if (!window.NotificationSettingsChanged)
            {
                _notificationSettings = await _notificationSettingsStore.LoadAsync()
                    .ConfigureAwait(true);
                ResetNotificationDigestDeadline();
            }
        }
    }

    private void OnLogbookClick(object sender, RoutedEventArgs eventArgs)
    {
        LogbookWindow window = new(_agentClient, _readOnlyStation)
        {
            Owner = this
        };
        window.ShowDialog();
    }

    private async void OnClosing(object? sender, CancelEventArgs eventArgs)
    {
        if (_closeApproved)
        {
            return;
        }

        eventArgs.Cancel = true;
        if (_isClosing)
        {
            return;
        }

        _isClosing = true;
        _operatorActivityTimer.Stop();
        SaveWindowPlacement();
        IsEnabled = false;
        _notificationLifetime.Cancel();
        _viewModel.BeginClose();
        if (_startupTask is not null)
        {
            try
            {
                await _startupTask.ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                // Startup was cancelled by this close request.
            }
        }

        await _viewModel.PrepareForCloseAsync(keepReceiving: ProductLaunchContext.Enabled &&
            ProductLaunchContext.Profile?.Role != CWCopilot.Storage.Settings.LaunchRole.Local).ConfigureAwait(true);
        await AudioMonitorActions.StopAsync().ConfigureAwait(true);
        try { await ProductLaunchContext.StopOwnedServerAsync().ConfigureAwait(true); }
        catch (OperationCanceledException) { WriteDiagnosticLog("Local server shutdown exceeded the wait limit."); }
        WriteDiagnosticLog("CWCopilot Desktop window is closing.");
        _closeApproved = true;
        _ = Dispatcher.BeginInvoke(new Action(Close));
    }

    private void SaveWindowPlacement()
    {
        Rect bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;
        if (bounds.IsEmpty ||
            bounds.Width <= 0 ||
            bounds.Height <= 0)
        {
            bounds = new Rect(Left, Top, Width, Height);
        }

        DesktopWindowPlacement placement = DesktopWindowPlacementPolicy.Clamp(
            new DesktopWindowPlacement(
                bounds.Left,
                bounds.Top,
                bounds.Width,
                bounds.Height,
                WindowState == WindowState.Maximized),
            DesktopWindowWorkArea.Get(this),
            MinWidth,
            MinHeight,
            Width,
            Height);
        if (!_windowPlacementStore.TrySave(placement))
        {
            WriteDiagnosticLog("Desktop window placement could not be saved.");
        }
    }

    private void OnClosed(object? sender, EventArgs eventArgs)
    {
        ProductLaunchContext.LocalWindowInstance?.Dispose();
        ProductLaunchContext.LocalWindowInstance = null;
        Dispose();
        if (_launchAfterClose is { } profile)
        {
            ProductLaunchContext.StartProfile(profile).Dispose();
            return;
        }
        if (!_restartAfterClose || string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath)
            {
                UseShellExecute = true,
                WorkingDirectory = AppContext.BaseDirectory,
                Arguments = DesktopInstanceContext.RestartArguments
            });
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            MessageBox.Show(
                UiText.Format("RestartFailedBody", UiText.DescribeFailure(exception)),
                UiText.Get("RestartCwcopilotTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    public void Dispose()
    {
        _operatorActivityTimer.Stop();
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _isClosing = true;
        _viewModel.BeginClose();
        _viewModel.TrafficMessages.CollectionChanged -= OnTrafficCollectionChanged;
        _viewModel.Timeline.CollectionChanged -= OnTimelineCollectionChanged;
        _viewModel.QsoTimelineRows.CollectionChanged -= OnQsoRowsChanged;
        _viewModel.PropertyChanged -= OnMonitoringStateChanged;
        _viewModel.AgentEventReceived -= OnAgentEventReceived;
        _viewModel.AgentConnectionLost -= OnAgentConnectionLost;
        _viewModel.QsoStarted -= OnQsoStarted;
        _notificationLifetime.Cancel();
        try
        {
            _notificationDigestTask?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        WriteDiagnosticLog("CWCopilot Desktop stopped.");
        _viewModel.Dispose();
        _operatingPreferencesStore.Dispose();
        _cwStylePreferencesStore.Dispose();
        _pendingSessionDraftStore.Dispose();
        _notificationSettingsStore.Dispose();
        _notificationHttpClient.Dispose();
        _eventHttpClient.Dispose();
        _httpClient.Dispose();
        _diagnosticLog?.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnFollowStation(object sender, RoutedEventArgs args) => _viewModel.FollowStationTuning();

    private async void OnOperatorActivityTick(object? sender, EventArgs args)
    {
        if (_operatorActivityBusy || _disposed || _isClosing) return;
        _operatorActivityBusy = true;
        try
        {
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_notificationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            await _viewModel.CheckStationStatusAsync(timeout.Token).ConfigureAwait(true);
            if (_viewModel.SupportsStationSession)
            {
                await _viewModel.RefreshStationSessionAsync(timeout.Token).ConfigureAwait(true);
                return;
            }
            if (_viewModel.HasControl && _viewModel.ControlLeaseToken is { } lease)
            {
                using HttpRequestMessage request = new(HttpMethod.Put, "api/v1/operator/activity")
                { Content = JsonContent.Create(_viewModel.CaptureOperatorActivity()) };
                request.Headers.Add(AgentProtocol.LeaseHeaderName, lease);
                using HttpResponseMessage response = await _httpClient.SendAsync(request, timeout.Token).ConfigureAwait(true);
            }
            else
            {
                using HttpResponseMessage response = await _httpClient.GetAsync("api/v1/operator/activity", timeout.Token).ConfigureAwait(true);
                if (response.StatusCode is System.Net.HttpStatusCode.NoContent or System.Net.HttpStatusCode.NotFound)
                    _viewModel.ClearObservedOperatorActivity();
                else if (response.IsSuccessStatusCode)
                {
                    OperatorActivity? activity = await response.Content.ReadFromJsonAsync<OperatorActivity>(timeout.Token).ConfigureAwait(true);
                    if (activity is not null) _viewModel.ObserveOperatorActivity(activity);
                    else _viewModel.ClearObservedOperatorActivity();
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException or InvalidDataException) { }
        finally { _operatorActivityBusy = false; }
    }

    private static StreamWriter? TryCreateDiagnosticLog()
    {
        try
        {
            string directory = DesktopInstanceContext.ResolveDataPaths(
                AppContext.BaseDirectory).UserDiagnosticsDirectory;
            Directory.CreateDirectory(directory);
            string timestamp = DateTime.UtcNow.ToString(
                "yyyyMMddTHHmmssZ",
                System.Globalization.CultureInfo.InvariantCulture);
            return new StreamWriter(
                Path.Combine(
                    directory,
                    $"cwcopilot-desktop-{timestamp}-{Environment.ProcessId}.log"),
                append: false,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true
            };
        }
        catch (Exception exception) when (exception is IOException or
            UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteDiagnosticLog(string message)
    {
        if (_diagnosticLog is null)
        {
            return;
        }

        try
        {
            lock (_diagnosticLog)
            {
                _diagnosticLog.WriteLine(
                    $"{DateTimeOffset.UtcNow:O} {message.ReplaceLineEndings(" ")}");
            }
        }
        catch (Exception exception) when (exception is IOException or
            ObjectDisposedException)
        {
            // A diagnostic-file failure must not block STOP or GUI shutdown.
        }
    }

    private bool ConfirmCqRobotArm(CqRobotArmPreview preview)
    {
        string frequency = (preview.FrequencyHz / 1_000_000d).ToString(
            "0.000000",
            System.Globalization.CultureInfo.InvariantCulture);
        string bodyKey = _viewModel.IsSimulationAgent
            ? "ConfirmQsoRobotSimulationBody"
            : "ConfirmQsoRobotBody";
        MessageBoxResult result = MessageBox.Show(
            this,
            UiText.Format(
                bodyKey,
                preview.InitiateCq
                    ? UiText.Get("ReplyAndCallCq")
                    : UiText.Get("ReplyOnly"),
                frequency,
                preview.WordsPerMinute,
                preview.HumanizedTiming
                    ? UiText.Get("HumanKeying")
                    : UiText.Get("EvenRhythm"),
                preview.RfPowerLevel,
                preview.InitiateCq
                    ? UiText.Format(
                        "ConfirmQsoRobotCqDetails",
                        preview.MaximumCqCalls,
                        preview.QuietSeconds,
                        preview.ReplyWaitSeconds,
                        preview.CycleListenSeconds)
                    : UiText.Get("ConfirmQsoRobotNoOwnCq"),
                preview.SessionDurationSeconds,
                AgentProtocol.MaximumCqRobotTransmissionsPerSession),
            UiText.Get("ConfirmQsoRobotTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        return result == MessageBoxResult.Yes;
    }

    private bool ConfirmAiRobotArm(AiRobotArmPreview preview)
    {
        string frequency = (preview.FrequencyHz / 1_000_000d).ToString(
            "0.000000",
            System.Globalization.CultureInfo.InvariantCulture);
        MessageBoxResult result = MessageBox.Show(
            this,
            UiText.Format(
                "ConfirmAiRobotBody",
                preview.ProviderDisplayName,
                preview.RemoteCallsign ?? UiText.Get("AutomaticCorrespondent"),
                frequency,
                preview.WordsPerMinute,
                preview.HumanizedTiming
                    ? UiText.Get("HumanKeying")
                    : UiText.Get("EvenRhythm"),
                preview.RfPowerLevel,
                preview.SessionDurationSeconds,
                preview.MaximumMessages),
            UiText.Get("ConfirmAiRobotTitle"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning,
            MessageBoxResult.No);
        return result == MessageBoxResult.Yes;
    }

    private void OnTimelineScrollChanged(object sender, ScrollChangedEventArgs eventArgs)
    {
        if (eventArgs.ExtentHeightChange != 0)
        {
            return;
        }

        _timelineFollowNewest = eventArgs.VerticalOffset <= 0.5;
    }

    private void OnTrafficScrollChanged(object sender, ScrollChangedEventArgs eventArgs)
    {
        if (eventArgs.ExtentHeightChange != 0)
        {
            return;
        }

        _trafficFollowNewest = eventArgs.VerticalOffset <= 0.5;
    }

    private void OnTrafficItemRightClick(object sender, MouseButtonEventArgs eventArgs)
    {
        if (sender is ListBox listBox &&
            eventArgs.OriginalSource is DependencyObject origin &&
            ItemsControl.ContainerFromElement(
                listBox,
                origin) is ListBoxItem item)
        {
            item.IsSelected = true;
            item.Focus();
        }
    }

    private void OnTrafficContextMenuOpened(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is ContextMenu menu &&
            menu.Items.Count >= 3 &&
            menu.Items[0] is MenuItem copyItem &&
            menu.Items[2] is MenuItem prepareItem)
        {
            copyItem.IsEnabled = TrafficList.SelectedItem is OperatorTrafficItem;
            prepareItem.IsEnabled = _viewModel.CanPrepareReceivedQso && TrafficList.SelectedItem is OperatorTrafficItem
            {
                IsReceived: true
            };
        }
    }

    private void OnCopyTrafficMenuClick(object sender, RoutedEventArgs eventArgs)
    {
        if (TrafficList.SelectedItem is not OperatorTrafficItem selected)
        {
            return;
        }

        try
        {
            Clipboard.SetText(selected.Text);
            _viewModel.NotifyTrafficCopied(selected);
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            MessageBox.Show(
                this,
                UiText.Get("ClipboardBusy"),
                UiText.Get("CopyFailedTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private void OnPrepareQsoMenuClick(object sender, RoutedEventArgs eventArgs)
    {
        OperatorTrafficItem? selected = TrafficList.SelectedItem is OperatorTrafficItem { IsReceived: true } received
            ? received : _viewModel.TrafficMessages.Where(t => t.IsReceived).OrderByDescending(t => t.Timestamp).FirstOrDefault();
        if (selected is not null)
        {
            _viewModel.PrepareQsoFromTraffic(selected);
        }
    }

    private void OnTrafficCollectionChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        if (eventArgs.NewItems is not null)
        {
            foreach (object? value in eventArgs.NewItems)
            {
                if (value is OperatorTrafficItem item)
                {
                    _ = PublishTrafficNotificationAsync(item);
                }
            }
        }
        if (!_trafficFollowNewest || _trafficScrollPending || _viewModel.TrafficMessages.Count == 0)
        {
            return;
        }

        _trafficScrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _trafficScrollPending = false;
            if (!_disposed && !_isClosing && _trafficFollowNewest && _viewModel.TrafficMessages.FirstOrDefault() is { } newest)
                TrafficList.ScrollIntoView(newest);
        });
    }

    private void OnTimelineCollectionChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        if (!_timelineFollowNewest || _timelineScrollPending || _viewModel.Timeline.Count == 0)
        {
            return;
        }

        _timelineScrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _timelineScrollPending = false;
            if (!_disposed && !_isClosing && _timelineFollowNewest && _viewModel.Timeline.FirstOrDefault() is { } newest)
                TimelineList.ScrollIntoView(newest);
        });
    }

    private void OnAgentEventReceived(AgentEvent agentEvent)
    {
        if (agentEvent.DecodedCw is not null)
        {
            _ = PublishNotificationAsync(new NotificationEvent(
                NotificationEventKinds.DecodedFragment,
                agentEvent.TimestampUtc,
                UiText.Get("NotifyDecoderTitle"),
                agentEvent.DecodedCw.Text,
                FrequencyHz: _viewModel.ConfirmedRadioFrequencyHz,
                DeduplicationKey: $"decoded|{agentEvent.Sequence}"));
        }

        if (agentEvent.Type == AgentEventType.QsoLogged &&
            agentEvent.LoggedQso is AgentLogbookEntry qso)
        {
            long? frequencyHz = qso.FrequencyMegahertz is decimal frequencyMegahertz
                ? checked((long)Math.Round(
                    frequencyMegahertz * 1_000_000m,
                    MidpointRounding.AwayFromZero))
                : null;
            _ = PublishNotificationAsync(new NotificationEvent(
                NotificationEventKinds.QsoCompleted,
                agentEvent.TimestampUtc,
                UiText.Get("NotifyCompleteTitle"),
                $"{qso.Callsign}; RST {qso.RstSent}/{qso.RstReceived}.",
                qso.Callsign,
                frequencyHz,
                $"qso-completed|{qso.StartedAtUtc:O}|{qso.Callsign}"));

            string transcript = BuildQsoTranscript(qso.StartedAtUtc);
            if (!string.IsNullOrWhiteSpace(transcript))
            {
                _ = PublishNotificationAsync(new NotificationEvent(
                    NotificationEventKinds.QsoTranscript,
                    agentEvent.TimestampUtc,
                    UiText.Get("NotifyTranscriptTitle"),
                    transcript,
                    qso.Callsign,
                    frequencyHz,
                    $"qso-transcript|{qso.StartedAtUtc:O}|{qso.Callsign}"));
            }
        }

        NotificationEventKinds? failureKind =
            AgentNotificationEventClassifier.ClassifyFailure(agentEvent);
        if (failureKind is not null)
        {
            string localizedMessage = Localization.UiText.DescribeAgentEvent(agentEvent);
            _ = PublishNotificationAsync(new NotificationEvent(
                failureKind.Value,
                agentEvent.TimestampUtc,
                "CWCopilot",
                localizedMessage,
                DeduplicationKey: $"warning|{agentEvent.Code ?? agentEvent.Type.ToString()}"));
        }
    }

    private void OnAgentConnectionLost(string message) =>
        _ = PublishNotificationAsync(new NotificationEvent(
            NotificationEventKinds.AgentDisconnected,
            DateTimeOffset.UtcNow,
            UiText.Get("NotifyDisconnectedTitle"),
            UiText.Get("NotifyConnectingBody"),
            DeduplicationKey: "agent-disconnected"));

    private void OnQsoStarted(QsoLifecycleNotification qso) =>
        _ = PublishNotificationAsync(new NotificationEvent(
            NotificationEventKinds.QsoStarted,
            qso.TimestampUtc,
            UiText.Get("NotifyStartTitle"),
            UiText.Format("NotifyStartBody", qso.RemoteCallsign),
            qso.RemoteCallsign,
            qso.FrequencyHz,
            $"qso-started|{qso.TimestampUtc:O}|{qso.RemoteCallsign}"));

    private string BuildQsoTranscript(DateTimeOffset startedAtUtc)
    {
        string[] lines = _viewModel.TrafficMessages
            .Where(item => item.Timestamp.ToUniversalTime() >= startedAtUtc)
            .OrderBy(static item => item.Timestamp)
            .Take(50)
            .Select(static item =>
                $"{item.Timestamp.ToLocalTime():HH:mm:ss} {item.Direction}: {item.Text}")
            .ToArray();
        return string.Join(Environment.NewLine, lines);
    }

    private Task PublishTrafficNotificationAsync(OperatorTrafficItem item)
    {
        NotificationEventKinds kind = CwNotificationEventClassifier.ClassifyTraffic(
            item.IsTransmitted,
            item.Text,
            _viewModel.HasConfiguredOperator ? _viewModel.OperatorCallsign : null);
        return PublishNotificationAsync(new NotificationEvent(
            kind,
            item.Timestamp,
            item.IsTransmitted ? "CWCopilot TX" : "CWCopilot RX",
            item.Text,
            FrequencyHz: item.FrequencyHz,
            DeduplicationKey: $"{item.Direction}|{item.Timestamp:O}|{item.Text}"));
    }

    private async Task PublishNotificationAsync(NotificationEvent notification)
    {
        try
        {
            CountNotification(notification.Kind);
            if (ProductLaunchContext.Profile is { ServerAlerts: true, Training: false, Role: not LaunchRole.Client } &&
                ServerAlerts.Handles(notification.Kind)) return;
            IReadOnlyList<NotificationDeliveryResult> results =
                await _notificationDispatcher.PublishAsync(
                        _notificationSettings,
                        notification)
                    .ConfigureAwait(false);
            foreach (NotificationDeliveryResult result in results.Where(
                static item => !item.Delivered && item.StatusCode != "rate_limited"))
            {
                WriteDiagnosticLog(
                    $"Notification delivery failed; destination={result.DestinationId}; " +
                    $"status={result.StatusCode}; error={result.Error ?? "-"}. ");
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or
            InvalidOperationException or OperationCanceledException)
        {
            WriteDiagnosticLog($"Notification dispatcher rejected event: {exception.Message}");
        }
    }

    private void CountNotification(NotificationEventKinds kinds)
        => _notificationDigest.Record(kinds);

    private async Task RunNotificationDigestAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken)
                .ConfigureAwait(false);
            if (!_notificationDigestSchedule.IsDue(DateTimeOffset.UtcNow) ||
                !_notificationSettings.EffectiveDestinations.Any(static destination =>
                    destination.Enabled &&
                    destination.Events.HasFlag(NotificationEventKinds.Digest)))
            {
                continue;
            }

            IReadOnlyDictionary<NotificationEventKinds, int> snapshot =
                _notificationDigest.Drain();
            ResetNotificationDigestDeadline();
            if (snapshot.Count == 0)
            {
                continue;
            }

            string text = NotificationDigestAccumulator.Format(snapshot);
            await PublishNotificationAsync(new NotificationEvent(
                    NotificationEventKinds.Digest,
                    DateTimeOffset.UtcNow,
                    UiText.Get("DigestTitle"),
                    text,
                    DeduplicationKey: $"digest|{_notificationDigestSchedule.NextUtc:O}"))
                .ConfigureAwait(false);
        }
    }

    private void ResetNotificationDigestDeadline() =>
        _notificationDigestSchedule.Reset(
            DateTimeOffset.UtcNow,
            _notificationSettings.DigestIntervalMinutes);

}
