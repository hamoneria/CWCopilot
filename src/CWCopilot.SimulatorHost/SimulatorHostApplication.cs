using System.Text.Json;
using System.Text.Json.Serialization;

namespace CWCopilot.SimulatorHost;

public static class SimulatorHostApplication
{
    public static WebApplication Create(
        string[] args,
        SimulatorHostOptions? options = null)
    {
        SimulatorHostOptions effectiveOptions = options ?? SimulatorHostOptions.Parse(args);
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
        builder.Services.AddHostedService<SyntheticAudioService>();
        builder.Services.AddHostedService<VirtualCorrespondentService>();
        builder.Services.AddHostedService<ParentProcessMonitorService>();
        builder.Services.ConfigureHttpJsonOptions(json =>
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddSingleton(serviceProvider =>
        {
            JsonSerializerOptions json = new(JsonSerializerDefaults.Web);
            json.Converters.Add(new JsonStringEnumConverter());
            return json;
        });

        WebApplication app = builder.Build();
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
        app.MapSimulatorEndpoints();
        return app;
    }

    public static WebApplication CreateEther(
        string[] args,
        SimulatorHostOptions? options = null)
    {
        SimulatorHostOptions effectiveOptions = options ?? SimulatorHostOptions.Parse(args);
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
        builder.Services.AddSingleton<VirtualEtherState>();
        builder.Services.AddHostedService<ParentProcessMonitorService>();
        builder.Services.ConfigureHttpJsonOptions(json =>
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

        WebApplication app = builder.Build();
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
        app.MapVirtualEtherEndpoints();
        return app;
    }
}
