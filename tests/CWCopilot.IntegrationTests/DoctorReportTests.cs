using CWCopilot.Audio.Discovery;
using CWCopilot.Cli;
using CWCopilot.Radio.Discovery;
using CWCopilot.Runtime.Diagnostics;

namespace CWCopilot.IntegrationTests;

public sealed class DoctorReportTests
{
    [Fact]
    public async Task DoctorWritesPrivateReportWithoutInternalIdsOrLocalPaths()
    {
        string tempDirectory = CreateTemporaryDirectoryPath();
        AudioDeviceInfo audioDevice = new(
            "synthetic-device-id-must-not-appear",
            "Synthetic USB audio input",
            AudioDeviceFlow.Input,
            isDefault: true);
        StringWriter output = new();

        try
        {
            int exitCode = await CliApplication.RunAsync(
                ["doctor", "--output", tempDirectory],
                output,
                new ThrowingSerialPortDiscovery(),
                new FakeAudioDeviceDiscovery([audioDevice]));

            Assert.Equal(3, exitCode);
            string reportPath = Assert.Single(Directory.GetFiles(tempDirectory, "*.log"));
            string report = await File.ReadAllTextAsync(reportPath);

            Assert.Contains("PRIVATE", report, StringComparison.Ordinal);
            Assert.Contains("Synthetic USB audio input", report, StringComparison.Ordinal);
            Assert.DoesNotContain("synthetic-device-id-must-not-appear", report, StringComparison.Ordinal);
            Assert.DoesNotContain(Environment.CurrentDirectory, report, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(Environment.UserName, report, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("<working-directory>", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteTemporaryDirectory(tempDirectory);
        }
    }

    [Fact]
    public async Task DoctorWithWarningsReturnsSuccessAndCreatesReport()
    {
        string tempDirectory = CreateTemporaryDirectoryPath();
        StringWriter output = new();

        try
        {
            int exitCode = await CliApplication.RunAsync(
                ["doctor", "--output", tempDirectory],
                output,
                new FakeSerialPortDiscovery([]),
                new FakeAudioDeviceDiscovery([]));

            Assert.Equal(0, exitCode);
            Assert.Single(Directory.GetFiles(tempDirectory, "*.log"));
            Assert.Contains(
                "ready with warnings",
                output.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteTemporaryDirectory(tempDirectory);
        }
    }

    private static string CreateTemporaryDirectoryPath() =>
        Path.Combine(Path.GetTempPath(), $"cwcopilot-tests-{Guid.NewGuid():N}");

    private static void DeleteTemporaryDirectory(string path)
    {
        string resolvedPath = Path.GetFullPath(path);
        string resolvedTemporaryRoot = Path.GetFullPath(Path.GetTempPath());
        if (Directory.Exists(resolvedPath) &&
            resolvedPath.StartsWith(resolvedTemporaryRoot, StringComparison.OrdinalIgnoreCase))
        {
            Directory.Delete(resolvedPath, recursive: true);
        }
    }

    private sealed class ThrowingSerialPortDiscovery : ISerialPortDiscovery
    {
        public IReadOnlyList<SerialPortDevice> Discover() =>
            throw new IOException(
                $"Cannot read {Environment.CurrentDirectory} for {Environment.UserName}.");
    }

    private sealed class FakeSerialPortDiscovery(IReadOnlyList<SerialPortDevice> devices)
        : ISerialPortDiscovery
    {
        public IReadOnlyList<SerialPortDevice> Discover() => devices;
    }

    private sealed class FakeAudioDeviceDiscovery(IReadOnlyList<AudioDeviceInfo> devices)
        : IAudioDeviceDiscovery
    {
        public IReadOnlyList<AudioDeviceInfo> DiscoverActiveDevices() => devices;
    }
}
