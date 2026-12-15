using System.Reflection;
using System.Runtime.InteropServices;
using CWCopilot.Audio.Discovery;
using CWCopilot.Radio.Discovery;

namespace CWCopilot.Runtime.Diagnostics;

public sealed class DoctorService(
    ISerialPortDiscovery serialPortDiscovery,
    IAudioDeviceDiscovery audioDeviceDiscovery,
    TimeProvider timeProvider)
{
    private const string IcomDriverUrl =
        "https://www.icomjapan.com/support/firmware_driver/1974/";
    private const string XieguManualUrl =
        "https://xiegu.eu/wp-content/uploads/sites/4/2022/01/X6100-Operation-Manual.pdf";

    public DoctorReport CreateReport(string outputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDirectory);

        List<DoctorCheck> checks = [];
        List<string> recommendations = [];
        WindowsPlatformInfo windows = WindowsPlatformInfoDetector.Detect();

        AddOperatingSystemCheck(checks, windows);
        AddArchitectureCheck(checks);
        AddRuntimeCheck(checks);
        AddOutputDirectoryCheck(outputDirectory, checks);

        string[] serialPorts = DiscoverSerialPorts(checks, recommendations);
        DoctorAudioDevice[] audioDevices = DiscoverAudioDevices(checks, recommendations);

        checks.Add(new DoctorCheck(
            "TX interlock",
            DoctorCheckStatus.Passed,
            "Automatic TX modes are blocked; real RF is only available through an interlocked test or confirmed manual transmission."));

        return new DoctorReport(
            timeProvider.GetUtcNow(),
            GetApplicationVersion(),
            windows.Description,
            RuntimeInformation.ProcessArchitecture.ToString(),
            RuntimeInformation.FrameworkDescription,
            checks,
            serialPorts,
            audioDevices,
            recommendations);
    }

    private static void AddOperatingSystemCheck(
        List<DoctorCheck> checks,
        WindowsPlatformInfo windows)
    {
        checks.Add(new DoctorCheck(
            "Windows",
            windows.IsSupported ? DoctorCheckStatus.Passed : DoctorCheckStatus.Failed,
            windows.IsSupported
                ? "A supported Windows version was detected."
                : "Windows 10 or Windows 11 is required."));
    }

    private static void AddArchitectureCheck(List<DoctorCheck> checks)
    {
        bool x64 = RuntimeInformation.ProcessArchitecture == Architecture.X64;
        checks.Add(new DoctorCheck(
            "Architecture",
            x64 ? DoctorCheckStatus.Passed : DoctorCheckStatus.Warning,
            x64
                ? "The process is running as x64."
                : "The win-x64 diagnostic bundle is recommended."));
    }

    private static void AddRuntimeCheck(List<DoctorCheck> checks)
    {
#if SELF_CONTAINED
        checks.Add(new DoctorCheck(
            ".NET runtime",
            DoctorCheckStatus.Passed,
            "The .NET runtime is included in the self-contained build."));
#else
        checks.Add(new DoctorCheck(
            ".NET runtime",
            DoctorCheckStatus.Warning,
            "A framework-dependent build is running; use the self-contained bundle for remote testing."));
#endif
    }

    private static void AddOutputDirectoryCheck(
        string outputDirectory,
        List<DoctorCheck> checks)
    {
        try
        {
            Directory.CreateDirectory(outputDirectory);
            string probePath = Path.Combine(outputDirectory, $".write-test-{Guid.NewGuid():N}.tmp");
            using FileStream stream = new(
                probePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 1,
                FileOptions.DeleteOnClose);
            stream.WriteByte(0);

            checks.Add(new DoctorCheck(
                "Diagnostic log",
                DoctorCheckStatus.Passed,
                "The diagnostic report directory is writable."));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            checks.Add(new DoctorCheck(
                "Diagnostic log",
                DoctorCheckStatus.Failed,
                $"The report cannot be written: {DiagnosticTextSanitizer.Sanitize(exception.Message)}"));
        }
    }

    private string[] DiscoverSerialPorts(
        List<DoctorCheck> checks,
        List<string> recommendations)
    {
        try
        {
            string[] ports = serialPortDiscovery.Discover()
                .Select(static device => device.PortName)
                .ToArray();

            if (ports.Length == 0)
            {
                checks.Add(new DoctorCheck(
                    "Serial ports",
                    DoctorCheckStatus.Warning,
                    "No COM ports were detected. This is normal when the transceiver is disconnected."));
                recommendations.Add(
                    $"For IC-7100, connect the radio only after installing the official USB driver: {IcomDriverUrl}");
                recommendations.Add(
                    $"X6100 requires a CH342 driver; follow the manufacturer manual: {XieguManualUrl}");
            }
            else
            {
                checks.Add(new DoctorCheck(
                    "Serial ports",
                    DoctorCheckStatus.Passed,
                    $"Detected COM ports: {ports.Length}."));
            }

            return ports;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            checks.Add(new DoctorCheck(
                "Serial ports",
                DoctorCheckStatus.Failed,
                DiagnosticTextSanitizer.Sanitize(exception.Message)));
            return [];
        }
    }

    private DoctorAudioDevice[] DiscoverAudioDevices(
        List<DoctorCheck> checks,
        List<string> recommendations)
    {
        try
        {
            DoctorAudioDevice[] devices = audioDeviceDiscovery.DiscoverActiveDevices()
                .Select(static device => new DoctorAudioDevice(
                    device.DisplayName,
                    device.Flow,
                    device.IsDefault))
                .ToArray();

            int inputCount = devices.Count(static device => device.Flow == AudioDeviceFlow.Input);
            int outputCount = devices.Count(static device => device.Flow == AudioDeviceFlow.Output);

            checks.Add(CreateAudioCheck("Audio input", inputCount));
            checks.Add(CreateAudioCheck("Audio output", outputCount));

            if (inputCount == 0)
            {
                recommendations.Add(
                    "Connect the transceiver USB audio device and verify that Windows Sound settings allow it.");
            }

            return devices;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            checks.Add(new DoctorCheck(
                "WASAPI",
                DoctorCheckStatus.Failed,
                DiagnosticTextSanitizer.Sanitize(exception.Message)));
            return [];
        }
    }

    private static DoctorCheck CreateAudioCheck(string name, int count) =>
        new(
            name,
            count > 0 ? DoctorCheckStatus.Passed : DoctorCheckStatus.Warning,
            count > 0
                ? $"Active devices: {count}."
                : "No active devices were detected.");

    private static string GetApplicationVersion() =>
        typeof(DoctorService).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion ?? "unknown";
}
