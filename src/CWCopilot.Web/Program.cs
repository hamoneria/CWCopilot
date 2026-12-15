using CWCopilot.Web;

// Совместимость со старой точкой входа. QSO и робот теперь исполняются только сервером станции.
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
WebClientOptions options = WebClientOptions.FromConfiguration(builder.Configuration);
builder.WebHost.UseUrls(options.ListenUri.AbsoluteUri.TrimEnd('/'));
WebApplication app = builder.Build();
Uri operatorPanel = new(options.AgentUri, "operator/");
app.MapGet("/", () => Results.Redirect(operatorPanel.AbsoluteUri));
app.MapGet("/{**path}", () => Results.Redirect(operatorPanel.AbsoluteUri));
app.MapFallback(() => Results.Json(new { Code = "operator_panel_moved", Panel = operatorPanel.AbsoluteUri }, statusCode: 410));
await app.RunAsync().ConfigureAwait(false);

public partial class Program;
