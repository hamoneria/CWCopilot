using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Threading;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

public partial class App : System.Windows.Application
{
    private RustDeskHttpRelay? _rustDeskRelay;
    private int _fatalErrorReported;

    protected override async void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        base.OnStartup(e);
        System.Windows.Media.Imaging.BitmapFrame applicationIcon =
            System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(
                "pack://application:,,,/CWCopilot.Desktop;component/Resources/CWCopilot.ico", UriKind.Absolute));
        applicationIcon.Freeze();
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) =>
            {
                if (sender is Window window && window.Icon is null)
                    window.SetCurrentValue(Window.IconProperty, applicationIcon);
            }));
        if (ProductLaunchContext.Enabled)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            string initialSettings = ProductLaunchContext.Profile is { } initialProfile
                ? Path.Combine(ProductLaunchContext.Root, "clients", initialProfile.Id, "settings")
                : Path.Combine(ProductLaunchContext.Root, "settings");
            DesktopLanguageSettings initialLanguage = await new DesktopLanguageSettingsStore(
                Path.Combine(initialSettings, "language.json")).LoadAsync().ConfigureAwait(true);
            UiText.ApplyLanguage(initialLanguage.Language);
            StartupWindow productStartup = new();
            productStartup.Show();
            try
            {
                if (!await ProductLaunchContext.PrepareAsync(productStartup).ConfigureAwait(true))
                {
                    productStartup.Close(); Shutdown(0); return;
                }
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or ArgumentException or TimeoutException)
            {
                MessageBox.Show(UiText.DescribeFailure(exception), UiText.Get("ProductStartupTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
                productStartup.Close(); Shutdown(1); return;
            }
            productStartup.Close();
        }
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        DesktopInstanceContext.Configure(e.Args);
        if (!ProductLaunchContext.Enabled && DesktopInstanceContext.IsDefault &&
            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory).IsPortable)
        {
            PortableLocalDataMigrator.TryMigrate(AppContext.BaseDirectory);
        }
        CWCopilotDataPaths languagePaths =
            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory);
        DesktopLanguageSettings language = await new DesktopLanguageSettingsStore(
                Path.Combine(languagePaths.UserSettingsDirectory, "language.json"))
            .LoadAsync()
            .ConfigureAwait(true);
        UiText.ApplyLanguage(language.Language);
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(static (sender, _) => UiLocalizer.Apply((Window)sender)));
        ShutdownMode = ShutdownMode.OnExplicitShutdown;

        StartupWindow startupWindow = new();
        startupWindow.Show();
        try
        {
            if (!ProductLaunchContext.Enabled && e.Args.Any(static argument =>
                    argument.Equals("--configure", StringComparison.OrdinalIgnoreCase)))
            {
                startupWindow.Hide();
                if (!ShowConnectionSettings(startupWindow))
                {
                    startupWindow.Close();
                    Shutdown(0);
                    return;
                }

                startupWindow.Show();
            }

            DesktopStartupConfiguration configuration;
            while (true)
            {
                try
                {
                    configuration = await DesktopStartupConfiguration.LoadAsync(
                            AppContext.BaseDirectory)
                        .ConfigureAwait(true);
                    if (configuration.RustDeskCompatibilityRelay)
                    {
                        startupWindow.SetStatus(
                            UiText.Get("StartupRustDeskCompatibility"));
                        await DisposeRelayAsync().ConfigureAwait(true);
                        _rustDeskRelay = RustDeskHttpRelay.Start(configuration.AgentUri);
                        configuration = configuration with
                        {
                            AgentUri = _rustDeskRelay.LocalUri,
                            DisplayAgentUri = configuration.AgentUri,
                            RustDeskCompatibilityRelay = false
                        };
                    }

                    if (ProductLaunchContext.Enabled && configuration.RemoteAgent)
                    {
                        break;
                    }

                    Progress<string> progress = new(startupWindow.SetStatus);
                    await DesktopStartupCoordinator.EnsureAgentReadyAsync(
                            configuration,
                            progress,
                            unifiedProduct: ProductLaunchContext.Enabled)
                        .ConfigureAwait(true);
                    configuration = await DesktopStartupCoordinator.ResolveActiveStationAsync(
                            configuration)
                        .ConfigureAwait(true);
                    break;
                }
                catch (DesktopConnectionRequiredException exception)
                {
                    await DisposeRelayAsync().ConfigureAwait(true);
                    startupWindow.SetStatus(UiText.DescribeFailure(exception));
                    startupWindow.Hide();
                    if (!ShowConnectionSettings(startupWindow))
                    {
                        startupWindow.Close();
                        Shutdown(1);
                        return;
                    }

                    startupWindow.Show();
                }
            }

            MainWindow mainWindow = new(configuration,
                connectBeforeInitialize: ProductLaunchContext.Enabled && configuration.RemoteAgent);
            MainWindow = mainWindow;
            mainWindow.Show();
            ProductLaunchContext.LocalWindowInstance?.Attach(mainWindow);
            ShutdownMode = ShutdownMode.OnMainWindowClose;
            startupWindow.Close();
        }
        catch (Exception exception)
        {
            await DisposeRelayAsync().ConfigureAwait(true);
            startupWindow.Close();
            MessageBox.Show(
                UiText.Format(
                    "StartupFailedBody",
                    UiText.DescribeFailure(exception)),
                UiText.Get("StartupFailedTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        DisposeRelayAsync().GetAwaiter().GetResult();
        base.OnExit(e);
    }

    private void OnDispatcherUnhandledException(
        object sender,
        DispatcherUnhandledExceptionEventArgs eventArgs)
    {
        if (Interlocked.Exchange(ref _fatalErrorReported, 1) != 0)
        {
            return;
        }

        string reportPath = TryWriteFatalErrorReport(eventArgs.Exception);
        string reportHint = string.IsNullOrWhiteSpace(reportPath)
            ? UiText.Get("CrashReportWriteFailed")
            : UiText.Get("CrashReportSaved");
        MessageBox.Show(
            UiText.Format(
                "FatalUiErrorBody",
                UiText.DescribeFailure(eventArgs.Exception),
                reportHint),
            UiText.Get("FatalUiErrorTitle"),
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private static string TryWriteFatalErrorReport(Exception exception)
    {
        try
        {
            string directory = DesktopInstanceContext.ResolveDataPaths(
                AppContext.BaseDirectory).UserDiagnosticsDirectory;
            Directory.CreateDirectory(directory);
            string path = Path.Combine(
                directory,
                $"cwcopilot-desktop-crash-{DateTime.UtcNow:yyyyMMddTHHmmssZ}-" +
                $"{Environment.ProcessId}.log");
            File.WriteAllText(
                path,
                $"TimestampUtc: {DateTimeOffset.UtcNow:O}{Environment.NewLine}" +
                $"Exception: {exception.GetType().Name}{Environment.NewLine}" +
                $"Message: {SanitizeDiagnosticMessage(exception.Message)}" +
                Environment.NewLine);
            return path;
        }
        catch (Exception writeException) when (writeException is IOException or
            UnauthorizedAccessException or NotSupportedException)
        {
            return string.Empty;
        }
    }

    private static string SanitizeDiagnosticMessage(string message)
    {
        string sanitized = message.ReplaceLineEndings(" ");
        if (!string.IsNullOrWhiteSpace(Environment.UserName))
        {
            sanitized = sanitized.Replace(
                Environment.UserName,
                "<user>",
                StringComparison.OrdinalIgnoreCase);
        }

        return Regex.Replace(
            sanitized,
            @"(?i)\b[A-Z]:\\[^\r\n;]+",
            "<local-path>");
    }

    private static bool ShowConnectionSettings(Window owner)
    {
        ConnectionSettingsWindow window = new(AppContext.BaseDirectory)
        {
            Owner = owner
        };
        return window.ShowDialog() == true;
    }

    private async Task DisposeRelayAsync()
    {
        if (_rustDeskRelay is null)
        {
            return;
        }

        // OnExit invokes this synchronously on the WPF dispatcher. Capturing that
        // context would deadlock after the window disappears and keep the exe locked.
        await _rustDeskRelay.DisposeAsync().ConfigureAwait(false);
        _rustDeskRelay = null;
    }
}

