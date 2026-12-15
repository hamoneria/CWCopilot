using System.Net.Http.Headers;
using System.Text.Json;

namespace CWCopilot.AI;

internal static class AiHttpProviderHelpers
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web);

    public static HttpRequestMessage CreateJsonPost(Uri uri, object payload)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        HttpRequestMessage request = new(HttpMethod.Post, uri)
        {
            Content = new ByteArrayContent(json)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json")
        {
            CharSet = "utf-8"
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    public static string RequireModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new AiProviderException(
                "model_required",
                "Specify an AI model identifier from the provider console or local server.");
        }

        return model.Trim();
    }

    public static string RequireCredential(string? credential)
    {
        if (string.IsNullOrWhiteSpace(credential))
        {
            throw new AiProviderException(
                "credential_required",
                "The selected AI provider requires a user-supplied key.");
        }

        return ValidateHeaderValue(credential.Trim());
    }

    public static string? OptionalCredential(string? credential) =>
        string.IsNullOrWhiteSpace(credential) ? null : ValidateHeaderValue(credential.Trim());

    public static string ExtractRequiredString(
        JsonElement root,
        string errorMessage,
        params string[] path)
    {
        JsonElement current = root;
        foreach (string segment in path)
        {
            if (segment == "[0]")
            {
                if (current.ValueKind != JsonValueKind.Array || current.GetArrayLength() == 0)
                {
                    throw InvalidResponse(errorMessage);
                }

                current = current[0];
            }
            else if (current.ValueKind != JsonValueKind.Object ||
                     !current.TryGetProperty(segment, out current))
            {
                throw InvalidResponse(errorMessage);
            }
        }

        if (current.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(current.GetString()))
        {
            throw InvalidResponse(errorMessage);
        }

        return current.GetString()!;
    }

    public static AiProviderException InvalidResponse(string message) =>
        new("invalid_response", message);

    private static string ValidateHeaderValue(string value)
    {
        if (value.Contains('\r', StringComparison.Ordinal) ||
            value.Contains('\n', StringComparison.Ordinal))
        {
            throw new AiProviderException(
                "credential_invalid",
                "The key contains invalid control characters.");
        }

        return value;
    }
}
