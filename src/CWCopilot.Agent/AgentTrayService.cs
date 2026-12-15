using System.Diagnostics;
using Microsoft.Win32;

namespace CWCopilot.Agent;

public sealed class AgentTrayService(
    AgentOptions options,
    CWCopilot.Storage.Settings.CWCopilotDataPaths dataPaths,
    AgentRuntimeState runtimeState,
    AgentEmergencyStopService emergencyStopService,
    IHostApplicationLifetime applicationLifetime,
    ILogger<AgentTrayService> logger) : IHostedService, IDisposable
{
    private const string StartupRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string StartupValueName = "CWCopilot Agent";
    private static readonly Action<ILogger, Exception?> TrayFailed =
        LoggerMessage.Define(
            LogLevel.Error,
            new EventId(2201, nameof(TrayFailed)),
            "Agent tray failed.");
    private readonly ManualResetEventSlim _stopped = new(initialState: true);
    private Thread? _thread;
    private TrayApplicationContext? _context;
    private bool _disposed;
    private volatile bool _exitRequested;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.TrayEnabled || !Environment.UserInteractive)
        {
            return Task.CompletedTask;
        }

        _stopped.Reset();
        _thread = new Thread(RunTray)
        {
            IsBackground = true,
            Name = "CWCopilot Agent tray"
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_thread is null) return Task.CompletedTask;
        _exitRequested = true;
        _context?.RequestExit();
        _stopped.Wait(TimeSpan.FromSeconds(3), cancellationToken);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _exitRequested = true;
        _context?.RequestExit();
        if (_stopped.Wait(TimeSpan.FromSeconds(3))) _stopped.Dispose();
        GC.SuppressFinalize(this);
    }

    private void RunTray()
    {
        try
        {
            System.Windows.Forms.Application.EnableVisualStyles();
            System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
            _context = new TrayApplicationContext(
                options,
                dataPaths,
                runtimeState,
                emergencyStopService,
                applicationLifetime);
            if (_exitRequested) _context.RequestExit();
            System.Windows.Forms.Application.Run(_context);
        }
        catch (Exception exception)
        {
            TrayFailed(logger, exception);
        }
        finally
        {
            _context?.Dispose();
            _context = null;
            _stopped.Set();
        }
    }

    private sealed class TrayApplicationContext : ApplicationContext
    {
        private readonly AgentOptions _options;
        private readonly CWCopilot.Storage.Settings.CWCopilotDataPaths _dataPaths;
        private readonly AgentRuntimeState _runtimeState;
        private readonly AgentEmergencyStopService _emergencyStopService;
        private readonly IHostApplicationLifetime _applicationLifetime;
        private readonly NotifyIcon _notifyIcon;
        private readonly Icon _applicationIcon;
        private readonly ToolStripMenuItem _statusItem;
        private readonly ToolStripMenuItem _startupItem;
        private readonly Control _dispatcher = new();
        private bool _closing;

        public TrayApplicationContext(
            AgentOptions options,
            CWCopilot.Storage.Settings.CWCopilotDataPaths dataPaths,
            AgentRuntimeState runtimeState,
            AgentEmergencyStopService emergencyStopService,
            IHostApplicationLifetime applicationLifetime)
        {
            _options = options;
            _dataPaths = dataPaths;
            _runtimeState = runtimeState;
            _emergencyStopService = emergencyStopService;
            _applicationLifetime = applicationLifetime;
            _dispatcher.CreateControl();

            ContextMenuStrip menu = new();
            menu.Opening += (_, _) => RefreshStatus();
            _statusItem = new ToolStripMenuItem("Agent is starting...") { Enabled = false };
            menu.Items.Add(_statusItem);
            menu.Items.Add(new ToolStripSeparator());
            if (options.ProductProfileId is not null)
                menu.Items.Add("Состояние сервера и адреса подключения", null, (_, _) => OpenProductProfile(configure: false, showStatus: true));
            menu.Items.Add(options.ProductProfileId is null ? "Open control interface" : "Открыть панель оператора", null, (_, _) => OpenControlInterface());
            menu.Items.Add("Open diagnostics", null, (_, _) => OpenDiagnostics());
            menu.Items.Add("Agent settings...", null, async (_, _) =>
                await ShowSettingsAsync().ConfigureAwait(true));
            _startupItem = new ToolStripMenuItem("Start with Windows")
            {
                Checked = IsStartupEnabled(),
                CheckOnClick = true
            };
            _startupItem.Click += (_, _) => SetStartupEnabled(_startupItem.Checked);
            menu.Items.Add(_startupItem);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Emergency STOP", null, async (_, _) =>
                await EmergencyStopAsync().ConfigureAwait(true));
            menu.Items.Add(options.ProductProfileId is null ? "Exit CWCopilot Agent" : "Завершить сервер CWCopilot", null, async (_, _) =>
                await ExitAgentAsync().ConfigureAwait(true));

            using (Stream iconStream = typeof(AgentTrayService).Assembly
                .GetManifestResourceStream("CWCopilot.Branding.ico")!)
            {
                using Icon sourceIcon = new(iconStream);
                _applicationIcon = (Icon)sourceIcon.Clone();
            }
            _notifyIcon = new NotifyIcon
            {
                Icon = _applicationIcon,
                Text = "CWCopilot · сервер станции",
                ContextMenuStrip = menu,
                Visible = true
            };
            _notifyIcon.DoubleClick += (_, _) => OpenControlInterface();
            RefreshStatus();
        }

        public void RequestExit()
        {
            if (_dispatcher.IsDisposed)
            {
                return;
            }

            _dispatcher.BeginInvoke(CloseTray);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _notifyIcon.Visible = false;
                _notifyIcon.Dispose();
                _applicationIcon.Dispose();
                _dispatcher.Dispose();
            }

            base.Dispose(disposing);
        }

        private void RefreshStatus()
        {
            CWCopilot.Contracts.AgentStatusResponse status = _runtimeState.GetSnapshot(lease: null);
            string activity = status.Radio.IsTransmitting
                ? "TX"
                : status.Audio.IsMonitoring
                    ? "RX"
                    : "idle";
            _statusItem.Text = $"Agent: {activity}; radio: {status.Radio.ConnectionState}";
        }

        private void OpenControlInterface()
        {
            if (_options.ProductProfileId is not null)
            {
                OpenProductProfile(configure: false);
                return;
            }
            if (!_options.HostedWebEnabled)
            {
                ShowMessage(
                    "The Web interface is not installed next to the Agent.",
                    ToolTipIcon.Warning);
                return;
            }

            UriBuilder uri = new(_options.HostedWebListenUri)
            {
                Host = "127.0.0.1"
            };
            OpenPath(uri.Uri.AbsoluteUri);
        }

        private void OpenDiagnostics()
        {
            string path = _dataPaths.MachineDiagnosticsDirectory;
            Directory.CreateDirectory(path);
            OpenPath(path);
        }

        private async Task EmergencyStopAsync()
        {
            AgentEmergencyStopResult result = await _emergencyStopService
                .ExecuteAsync("agent_tray")
                .ConfigureAwait(true);
            ShowMessage(
                result.SafeStateConfirmed
                    ? "STOP completed. Transmission stopped and the radio was disconnected."
                    : "STOP completed, but the safe radio state was not confirmed.",
                result.SafeStateConfirmed ? ToolTipIcon.Info : ToolTipIcon.Error);
            RefreshStatus();
        }

        private async Task ShowSettingsAsync()
        {
            if (_options.ProductProfileId is not null)
            {
                OpenProductProfile(configure: true);
                return;
            }
            using Form form = new()
            {
                Text = "CWCopilot Agent settings",
                Width = 520,
                Height = 330,
                MinimizeBox = false,
                MaximizeBox = false,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterScreen,
                ShowInTaskbar = true
            };
            using CheckBox trustedNetwork = new()
            {
                Left = 24,
                Top = 28,
                Width = 450,
                Text = "Allow access from a trusted LAN/VPN",
                Checked = _options.TrustedNetworkMode
            };
            using Label networkHint = new()
            {
                Left = 44,
                Top = 57,
                Width = 420,
                Height = 48,
                Text = "The Agent will listen on all interfaces on port 7310 and Web on 7320. " +
                    "Do not expose these ports directly to the Internet."
            };
            using CheckBox automaticTx = new()
            {
                Left = 24,
                Top = 120,
                Width = 450,
                Text = "Allow bounded automatic TX (QSO/AI robot)",
                Checked = _options.AutomaticTxCapabilityEnabled
            };
            using Label txHint = new()
            {
                Left = 44,
                Top = 149,
                Width = 420,
                Height = 44,
                Text = "Every session still requires a separate ARM action; STOP is always available."
            };
            using Button save = new()
            {
                Left = 276,
                Top = 220,
                Width = 100,
                Height = 34,
                Text = "Save",
                DialogResult = DialogResult.OK
            };
            using Button cancel = new()
            {
                Left = 386,
                Top = 220,
                Width = 90,
                Height = 34,
                Text = "Cancel",
                DialogResult = DialogResult.Cancel
            };
            form.Controls.AddRange(
                [trustedNetwork, networkHint, automaticTx, txHint, save, cancel]);
            form.AcceptButton = save;
            form.CancelButton = cancel;
            if (form.ShowDialog() != DialogResult.OK ||
                (trustedNetwork.Checked == _options.TrustedNetworkMode &&
                 automaticTx.Checked == _options.AutomaticTxCapabilityEnabled))
            {
                return;
            }

            if (trustedNetwork.Checked &&
                MessageBox.Show(
                    "Trusted network mode does not require a password. Enable it only on your " +
                    "own LAN/VPN and never expose ports 7310/7320 to the Internet. Continue?",
                    "Trusted network",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                return;
            }

            await AgentLocalConfigurationStore.SaveAsync(
                    trustedNetwork.Checked,
                    automaticTx.Checked)
                .ConfigureAwait(true);
            await _emergencyStopService.ExecuteAsync("agent_settings_restart")
                .ConfigureAwait(true);
            RestartAgent();
        }

        private void RestartAgent()
        {
            string executablePath = Environment.ProcessPath ??
                throw new InvalidOperationException(
                    "The CWCopilot Agent path is unavailable.");
            Process.Start(new ProcessStartInfo(
                executablePath,
                $"--wait-for-process {Environment.ProcessId}")
            {
                WorkingDirectory = AppContext.BaseDirectory,
                UseShellExecute = true
            });
            _applicationLifetime.StopApplication();
            CloseTray();
        }

        private async Task ExitAgentAsync()
        {
            if (_closing)
            {
                return;
            }

            _closing = true;
            try
            {
                await _emergencyStopService.ExecuteAsync("agent_tray_exit").ConfigureAwait(true);
            }
            finally
            {
                _applicationLifetime.StopApplication();
                CloseTray();
            }
        }

        private void CloseTray()
        {
            _notifyIcon.Visible = false;
            ExitThread();
        }

        private void ShowMessage(string message, ToolTipIcon icon) =>
            _notifyIcon.ShowBalloonTip(4_000, "CWCopilot Agent", message, icon);

        private static void OpenPath(string path) => Process.Start(
            new ProcessStartInfo(path) { UseShellExecute = true });

        private bool IsStartupEnabled()
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(StartupRegistryPath);
            return key?.GetValue(_options.ProductProfileId is { } id ? "CWCopilot-" + id : StartupValueName) is string;
        }

        private void SetStartupEnabled(bool enabled)
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(StartupRegistryPath, writable: true);
            if (!enabled)
            {
                key.DeleteValue(_options.ProductProfileId is { } id ? "CWCopilot-" + id : StartupValueName, throwOnMissingValue: false);
                return;
            }

            string executablePath = Environment.ProcessPath ??
                throw new InvalidOperationException(
                    "The CWCopilot Agent path is unavailable.");
            key.SetValue(_options.ProductProfileId is { } profileId ? "CWCopilot-" + profileId : StartupValueName,
                $"\"{executablePath}\"" + (_options.ProductProfileId is { } profile ? $" --launch-profile {profile} --background" : "") +
                (_options.ProductDataRoot is { } root ? $" --data-root \"{root}\"" : ""));
        }

        private void OpenProductProfile(bool configure, bool showStatus = false)
        {
            ProcessStartInfo start = new(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--launch-profile"); start.ArgumentList.Add(_options.ProductProfileId!);
            if (_options.ProductDataRoot is { } root)
            {
                start.ArgumentList.Add("--data-root"); start.ArgumentList.Add(root);
            }
            if (configure) start.ArgumentList.Add("--configure");
            else if (!showStatus) start.ArgumentList.Add("--open-client");
            Process.Start(start)?.Dispose();
        }
    }
}
