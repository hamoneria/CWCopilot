using System.Diagnostics;

namespace CWCopilot.Agent;

public sealed class AgentCompanionWebService(
    AgentOptions options,
    CWCopilot.Storage.Settings.CWCopilotDataPaths dataPaths,
    ILogger<AgentCompanionWebService> logger) : IHostedService, IDisposable
{
    private static readonly Action<ILogger, Exception?> WebUnavailable =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(2101, nameof(WebUnavailable)),
            "Companion Web executable is unavailable.");
    private static readonly Action<ILogger, Exception?> WebStarted =
        LoggerMessage.Define(
            LogLevel.Information,
            new EventId(2102, nameof(WebStarted)),
            "Companion Web host started.");
    private Process? _process;
    private StreamWriter? _logWriter;
    private bool _disposed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!options.HostedWebEnabled)
        {
            return Task.CompletedTask;
        }

        string? executablePath = options.HostedWebExecutablePath;
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            WebUnavailable(logger, null);
            return Task.CompletedTask;
        }

        string diagnosticsDirectory = dataPaths.MachineDiagnosticsDirectory;
        Directory.CreateDirectory(diagnosticsDirectory);
        string timestamp = DateTime.UtcNow.ToString(
            "yyyyMMddTHHmmssZ",
            System.Globalization.CultureInfo.InvariantCulture);
        _logWriter = new StreamWriter(
            Path.Combine(
                diagnosticsDirectory,
                $"cwcopilot-web-{timestamp}-{Environment.ProcessId}.log"),
            append: false)
        {
            AutoFlush = true
        };

        ProcessStartInfo startInfo = new(executablePath)
        {
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.Environment["CWCopilot__Web__Url"] =
            options.HostedWebListenUri.AbsoluteUri.TrimEnd('/');
        startInfo.Environment["CWCopilot__Web__AgentUrl"] =
            $"http://127.0.0.1:{options.ListenUri.Port}";
        startInfo.Environment["CWCopilot__Web__TrustedNetworkMode"] =
            (!options.HostedWebListenUri.IsLoopback).ToString();
        startInfo.Environment["CWCopilot__Web__OpenBrowser"] = "false";
        string? webCredential = options.RobotAccessToken ??
            options.AccessToken ??
            options.OperatorAccessToken;
        if (!string.IsNullOrWhiteSpace(webCredential))
        {
            startInfo.Environment["CWCopilot__Web__AgentAccessToken"] = webCredential;
        }

        _process = Process.Start(startInfo) ??
            throw new InvalidOperationException("Companion Web process could not be started.");
        _process.OutputDataReceived += OnOutputDataReceived;
        _process.ErrorDataReceived += OnOutputDataReceived;
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        WebStarted(logger, null);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (_process is { HasExited: false })
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit(5_000);
        }

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _process?.Dispose();
        _logWriter?.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnOutputDataReceived(object sender, DataReceivedEventArgs eventArgs)
    {
        if (eventArgs.Data is not null)
        {
            _logWriter?.WriteLine(eventArgs.Data);
        }
    }
}
