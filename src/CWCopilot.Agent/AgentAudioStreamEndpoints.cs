using System.Text.Json;
using CWCopilot.Contracts;

namespace CWCopilot.Agent;

internal static class AgentAudioStreamEndpoints
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapAudioStream(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/audio/stream", StreamAsync);

    private static async Task StreamAsync(HttpContext context, AgentAudioBroadcastHub audio)
    {
        context.Response.ContentType = "application/x-ndjson";
        context.Response.Headers.CacheControl = "no-store";
        await context.Response.StartAsync(context.RequestAborted).ConfigureAwait(false);
        await foreach (AgentAudioPcmFrame frame in audio.Subscribe(context.RequestAborted).ConfigureAwait(false))
        {
            await JsonSerializer.SerializeAsync(context.Response.Body, frame, JsonOptions, context.RequestAborted).ConfigureAwait(false);
            await context.Response.Body.WriteAsync("\n"u8.ToArray(), context.RequestAborted).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
        }
    }
}
