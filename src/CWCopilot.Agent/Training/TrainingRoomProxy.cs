using CWCopilot.Contracts;

namespace CWCopilot.Agent.Training;

// Клиент обращается к своей станции; адрес и пароль общей комнаты остаются на сервере.
internal sealed class TrainingRoomProxy : IDisposable
{
    private const string HopHeader = "X-CWCopilot-Training-Hop";
    private readonly HttpClient _http;

    public TrainingRoomProxy(TrainingStationOptions options)
    {
        _http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { BaseAddress = options.RoomUri, Timeout = TimeSpan.FromSeconds(5) };
        if (!string.IsNullOrEmpty(options.RoomToken))
            _http.DefaultRequestHeaders.Add(AgentProtocol.AccessTokenHeaderName, options.RoomToken);
    }

    public async Task<IResult> ForwardAsync(HttpContext context, string path)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        string hopValue = context.Request.Headers[HopHeader].ToString();
        int hops = 0;
        if (hopValue.Length > 0 && (!int.TryParse(hopValue, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out hops) || hops < 0))
            return Problem(StatusCodes.Status400BadRequest);
        if (hops >= 2)
            return Problem(StatusCodes.Status502BadGateway);
        using HttpRequestMessage request = new(new HttpMethod(context.Request.Method), path);
        request.Headers.Add(HopHeader, (hops + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method))
        {
            request.Content = new StreamContent(context.Request.Body);
            request.Content.Headers.ContentType = new("application/json");
        }
        try
        {
            using HttpResponseMessage response = await _http.SendAsync(request,
                HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return Problem(response.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict
                    ? (int)response.StatusCode : StatusCodes.Status502BadGateway);
            await using Stream source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using MemoryStream body = new();
            byte[] buffer = new byte[8192];
            int count;
            while ((count = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) != 0)
            {
                if (body.Length + count > 128 * 1024) return Problem(StatusCodes.Status502BadGateway);
                body.Write(buffer, 0, count);
            }
            return Results.Bytes(body.ToArray(), "application/json");
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        { return Problem(StatusCodes.Status504GatewayTimeout); }
        catch (Exception exception) when (exception is HttpRequestException or IOException)
        { return Problem(StatusCodes.Status502BadGateway); }
    }

    private static IResult Problem(int status) => Results.Json(
        new { Error = "Учебная комната недоступна или отклонила запрос. Проверьте её подключение в профиле станции." }, statusCode: status);

    public void Dispose() => _http.Dispose();
}
