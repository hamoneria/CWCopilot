using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using CWCopilot.Agent.Client;
using CWCopilot.Audio.Discovery;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Radio.Discovery;
using CWCopilot.Runtime.Diagnostics;
using CWCopilot.Runtime.Settings;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

internal static class DesktopStartupCoordinator
{
    private static readonly TimeSpan LocalProbeTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RemoteProbeTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AgentStartupTimeout = TimeSpan.FromSeconds(60);
    public static async Task EnsureAgentReadyAsync(
        DesktopStartupConfiguration configuration,
        IProgress<string>? progress = null,
        bool unifiedProduct = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (unifiedProduct)
        {
            // Единый EXE уже запустил сервер выбранного профиля. Первый health может
            // задержаться на холодном чтении сборки; отдельного Agent.exe здесь нет.
            progress?.Report(UiText.Get("StartupCheckingAgentConnection"));
            using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startup.CancelAfter(AgentStartupTimeout);
            try
            {
                while (!await IsAgentAvailableAsync(configuration, startup.Token).ConfigureAwait(false))
                    await Task.Delay(TimeSpan.FromMilliseconds(250), startup.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            { throw new TimeoutException(UiText.Get("StartupAgentTimeout")); }
            progress?.Report(UiText.Get("StartupAgentReady"));
            return;
        }
        CWCopilotDataPaths dataPaths =
            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory);
        await using StartupLog log = StartupLog.TryCreate(
            dataPaths.UserDiagnosticsDirectory);
        log.Write(
            $"Desktop bootstrap started; transport={DescribeTransport(configuration)}. ");

        progress?.Report(UiText.Get("StartupCheckingAgentConnection"));
        if (await IsAgentAvailableAsync(configuration, cancellationToken).ConfigureAwait(false))
        {
            log.Write("Agent is already ready.");
            progress?.Report(UiText.Get("StartupAgentReady"));
            return;
        }

        if (configuration.RemoteAgent)
        {
            log.Write("Remote Agent health check failed.");
            throw new DesktopConnectionRequiredException(
                UiText.Get("StartupRemoteAgentUnavailable"));
        }

        string agentPath = Path.Combine(AppContext.BaseDirectory, "CWCopilot.Agent.exe");
        if (!File.Exists(agentPath))
        {
            log.Write("Required packaged executable is missing.");
            throw new InvalidOperationException(
                UiText.Get("StartupAgentExecutableMissing"));
        }

        progress?.Report(UiText.Get("StartupCheckingRadioSettings"));
        await MigrateHardwareSettingsAsync(log, cancellationToken).ConfigureAwait(false);

        progress?.Report(UiText.Get("StartupCheckingComponents"));
        await RunComponentDoctorAsync(log, cancellationToken).ConfigureAwait(false);

        progress?.Report(UiText.Get("StartupStartingLocalAgent"));
        ProcessStartInfo startInfo = new(agentPath)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.Environment["CWCopilot__Agent__AutomaticTxCapabilityEnabled"] = "true";
        startInfo.Environment["CWCopilot__Agent__Url"] =
            configuration.AgentUri.AbsoluteUri.TrimEnd('/');
        startInfo.Environment["CWCopilot__Agent__RemoteAccessEnabled"] = "false";
        Process agentProcess = Process.Start(startInfo) ??
            throw new InvalidOperationException(
                UiText.Get("StartupAgentProcessCreateFailed"));
        log.Write("Local Agent process started.");

        DateTimeOffset deadline = DateTimeOffset.UtcNow + AgentStartupTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (agentProcess.HasExited)
            {
                log.Write($"Local Agent exited during startup; exitCode={agentProcess.ExitCode}.");
                agentProcess.Dispose();
                throw new InvalidOperationException(
                    UiText.Get("StartupAgentExited"));
            }

            if (await IsAgentAvailableAsync(configuration, cancellationToken).ConfigureAwait(false))
            {
                log.Write("Local Agent health is ready.");
                progress?.Report(UiText.Get("StartupAgentReady"));
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken)
                .ConfigureAwait(false);
        }

        log.Write("Local Agent startup timed out.");
        throw new TimeoutException(
            UiText.Get("StartupAgentTimeout"));
    }

    private static string DescribeTransport(DesktopStartupConfiguration configuration) =>
        configuration.RemoteAgent
            ? "remote-network"
            : "local-loopback";

    public static async Task<DesktopStartupConfiguration> ResolveActiveStationAsync(
        DesktopStartupConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        using HttpClient httpClient = new()
        {
            Timeout = configuration.RemoteAgent ? RemoteProbeTimeout : LocalProbeTimeout
        };
        AgentApiClient client = new(
            httpClient,
            configuration.AgentUri,
            configuration.AccessToken,
            "desktop-bootstrap");
        AgentSettingsResponse settings = await client.GetSettingsAsync(cancellationToken)
            .ConfigureAwait(false);
        AgentHealthResponse health = await client.GetHealthAsync(cancellationToken).ConfigureAwait(false);
        return configuration with
        {
            AgentStationProfileId = settings.StationProfileId,
            AgentStationProfileName = settings.StationProfileName,
            ServerId = settings.ServerId,
            IsTraining = settings.IsTraining,
            ReadOnlyObserver = configuration.ReadOnlyObserver || string.Equals(health.AccessRole, "Monitor", StringComparison.OrdinalIgnoreCase)
        };
    }

    private static async Task<bool> IsAgentAvailableAsync(
        DesktopStartupConfiguration configuration,
        CancellationToken cancellationToken)
    {
        using HttpClient httpClient = new()
        {
            Timeout = configuration.RemoteAgent ? RemoteProbeTimeout : LocalProbeTimeout
        };
        AgentApiClient client = new(
            httpClient,
            configuration.AgentUri,
            configuration.AccessToken,
            "desktop-bootstrap");
        try
        {
            _ = await client
                .GetHealthAsync(cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is HttpRequestException or
            TaskCanceledException or InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task MigrateHardwareSettingsAsync(
        StartupLog log,
        CancellationToken cancellationToken)
    {
        CWCopilotDataPaths dataPaths =
            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory);
        Icom7100SettingsCommand migration = new(
            new Icom7100SettingsStore(
                Path.Combine(dataPaths.MachineSettingsDirectory, "ic7100.json")),
            new WasapiAudioDeviceDiscovery(),
            dataPaths.MachineDiagnosticsDirectory);
        int exitCode = await migration.RunAsync(
                ["settings", "ic7100", "migrate"],
                TextWriter.Null,
                cancellationToken)
            .ConfigureAwait(false);
        log.Write($"Hardware settings migration completed; exitCode={exitCode}.");
    }

    private static async Task RunComponentDoctorAsync(
        StartupLog log,
        CancellationToken cancellationToken)
    {
        string diagnosticsDirectory = DesktopInstanceContext.ResolveDataPaths(
            AppContext.BaseDirectory).MachineDiagnosticsDirectory;
        DoctorService doctor = new(
            new SerialPortDiscovery(),
            new WasapiAudioDeviceDiscovery(),
            TimeProvider.System);
        DoctorReport report = doctor.CreateReport(diagnosticsDirectory);
        _ = await DoctorReportWriter.WriteAsync(
                report,
                diagnosticsDirectory,
                cancellationToken)
            .ConfigureAwait(false);
        log.Write(
            $"Component doctor completed; failures={report.HasFailures}; " +
            $"warnings={report.HasWarnings}.");
        if (report.HasFailures)
        {
            throw new InvalidOperationException(
                UiText.Get("StartupComponentDoctorFailed"));
        }
    }

    private sealed class StartupLog : IAsyncDisposable
    {
        private readonly StreamWriter? _writer;

        private StartupLog(StreamWriter? writer) => _writer = writer;

        public static StartupLog TryCreate(string diagnosticsDirectory)
        {
            try
            {
                Directory.CreateDirectory(diagnosticsDirectory);
                string timestamp = DateTime.UtcNow.ToString(
                    "yyyyMMddTHHmmssZ",
                    CultureInfo.InvariantCulture);
                StreamWriter writer = new(
                    Path.Combine(
                        diagnosticsDirectory,
                        $"cwcopilot-desktop-startup-{timestamp}-{Environment.ProcessId}.log"),
                    append: false,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true
                };
                return new StartupLog(writer);
            }
            catch (Exception exception) when (exception is IOException or
                UnauthorizedAccessException)
            {
                return new StartupLog(null);
            }
        }

        public void Write(string message) =>
            _writer?.WriteLine(
                $"{DateTimeOffset.UtcNow:O} {message.ReplaceLineEndings(" ")}");

        public ValueTask DisposeAsync()
        {
            _writer?.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
