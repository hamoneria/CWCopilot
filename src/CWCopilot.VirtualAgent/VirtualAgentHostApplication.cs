using System.Text.Json;
using System.Text.Json.Serialization;
using CWCopilot.SimulatorHost;

namespace CWCopilot.VirtualAgent;

public static class VirtualAgentHostApplication
{
    public static WebApplication Create(
        string[] args,
        VirtualAgentOptions? options = null)
    {
        VirtualAgentOptions effectiveOptions = options ?? VirtualAgentOptions.Parse(args);
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.WebHost.UseUrls(effectiveOptions.ListenUri.AbsoluteUri.TrimEnd('/'));
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxRequestBodySize = 16 * 1024;
        });
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.AddSingleton(effectiveOptions);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<SimulatorEventHub>();
        builder.Services.AddSingleton<SimulatorState>();
        builder.Services.AddSingleton<VirtualAgentStateStore>();
        builder.Services.AddSingleton(new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(3)
        });
        builder.Services.AddHostedService<SyntheticAudioService>();
        builder.Services.AddHostedService<VirtualEtherAgentService>();
        builder.Services.AddHostedService<VirtualAgentPersistenceService>();
        builder.Services.ConfigureHttpJsonOptions(json =>
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddSingleton(serviceProvider =>
        {
            JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
            json.Converters.Add(new JsonStringEnumConverter());
            return json;
        });

        WebApplication app = builder.Build();
        VirtualAgentStateStore store =
            app.Services.GetRequiredService<VirtualAgentStateStore>();
        if (store.Load() is { } saved)
        {
            app.Services.GetRequiredService<SimulatorState>()
                .ImportPersistentState(saved);
        }
        app.Use(async (context, next) =>
        {
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.Append("X-CWCopilot-Simulation", "true");
            try
            {
                await next(context).ConfigureAwait(false);
            }
            catch (SimulatorApiException exception)
            {
                if (context.Response.HasStarted)
                {
                    throw;
                }
                context.Response.StatusCode = exception.StatusCode;
                await context.Response.WriteAsJsonAsync(
                        new
                        {
                            Error = exception.Message,
                            Code = exception.ErrorCode
                        },
                        context.RequestAborted)
                    .ConfigureAwait(false);
            }
        });
        app.MapSimulatorEndpoints(includeLegacySimulationControl: false);
        return app;
    }
}
