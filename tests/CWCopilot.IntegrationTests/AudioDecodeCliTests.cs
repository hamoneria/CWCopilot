using CWCopilot.Audio.Diagnostics;
using CWCopilot.Cli;

namespace CWCopilot.IntegrationTests;

public sealed class AudioDecodeCliTests
{
    [Fact]
    public async Task DecodeReportsFileNameButNotPrivateDirectory()
    {
        const int sampleRate = 48_000;
        string privateDirectory = Path.Combine(
            Path.GetTempPath(),
            $"cwcopilot-private-{Guid.NewGuid():N}");
        string path = Path.Combine(privateDirectory, "synthetic-no-message.wav");
        float[] samples = Enumerable.Range(0, sampleRate)
            .Select(index => (float)(0.1 * Math.Sin(2 * Math.PI * 700 * index / sampleRate)))
            .ToArray();
        Directory.CreateDirectory(privateDirectory);

        try
        {
            FloatWaveFileWriter.Write(path, sampleRate, channels: 1, samples);
            StringWriter output = new();

            int exitCode = await CliApplication.RunAsync(
                ["audio", "decode", "--wav", path],
                output);

            string text = output.ToString();
            Assert.Equal(0, exitCode);
            Assert.Contains("synthetic-no-message.wav", text, StringComparison.Ordinal);
            Assert.Contains(
                "no decodable CW signal was detected",
                text,
                StringComparison.Ordinal);
            Assert.DoesNotContain(privateDirectory, text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(privateDirectory, recursive: true);
        }
    }
}
