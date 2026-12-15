using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CWCopilot.Contracts;

namespace CWCopilot.Agent.Client;

public interface IAgentAudioStreamClient
{
    IAsyncEnumerable<AgentAudioPcmFrame> WatchAudioAsync(CancellationToken cancellationToken = default);
}

public sealed partial class AgentApiClient : IAgentAudioStreamClient
{
    public async IAsyncEnumerable<AgentAudioPcmFrame> WatchAudioAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "api/v1/audio/stream");
        using HttpResponseMessage response = await _eventHttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using StreamReader reader = new(stream);
        await foreach (string line in ReadAudioLinesAsync(reader, cancellationToken).ConfigureAwait(false))
        {
            AgentAudioPcmFrame frame = JsonSerializer.Deserialize<AgentAudioPcmFrame>(line, JsonOptions)
                ?? throw new InvalidDataException("Некорректный аудиопакет.");
            if (frame.SampleRate != 16000 || frame.Channels != 1 || frame.Pcm16 is null || frame.Pcm16.Length is 0 or > 64_000 || frame.Pcm16.Length % 2 != 0)
                throw new InvalidDataException("Неподдерживаемый формат аудиопотока.");
            yield return frame;
        }
    }

    private static async IAsyncEnumerable<string> ReadAudioLinesAsync(TextReader reader,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        const int maximumLineLength = 128_000;
        char[] buffer = new char[4096];
        StringBuilder line = new();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            int start = 0;
            for (int index = 0; index < count; index++)
            {
                if (buffer[index] != '\n') continue;
                if (line.Length + index - start > maximumLineLength) throw new InvalidDataException("Слишком большой аудиопакет.");
                line.Append(buffer, start, index - start);
                yield return line.ToString();
                line.Clear();
                start = index + 1;
            }
            if (line.Length + count - start > maximumLineLength) throw new InvalidDataException("Слишком большой аудиопакет.");
            line.Append(buffer, start, count - start);
        }
        if (line.Length > 0) yield return line.ToString();
    }
}
