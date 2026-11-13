using System.Net;
using System.Text.Json;

namespace Udir.Chatbot.Infrastructure;

/// <summary>
/// Puts Ollama's error message into the exception for failed responses. OllamaSharp only reads the
/// body of a 400 response; for any other failure it calls
/// <see cref="HttpResponseMessage.EnsureSuccessStatusCode"/>, whose message ("Response status code does
/// not indicate success: 404 (Not Found).") cannot tell a missing model
/// (<c>{"error":"model \"x\" not found, try pulling it first"}</c>) from a wrong base URL.
/// </summary>
/// <remarks>
/// For every unsuccessful status except 400 Bad Request (left to OllamaSharp), throws an
/// <see cref="HttpRequestException"/> with the original <see cref="HttpRequestException.StatusCode"/>
/// and the message <c>Ollama returned {status} ({reason}): {error}</c>, where <c>error</c> is the
/// body's <c>error</c> property or, if there is none, the raw body truncated to 500 characters
/// (or <c>(empty response body)</c>).
/// </remarks>
public sealed class OllamaErrorDetailsHandler : DelegatingHandler
{
    private const int MaxErrorBodyLength = 500;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);

        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.BadRequest)
        {
            return response;
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            throw new HttpRequestException(
                $"Ollama returned {(int)response.StatusCode} ({response.ReasonPhrase}): {ReadError(body)}",
                inner: null,
                response.StatusCode);
        }
    }

    private static string ReadError(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "(empty response body)";
        }

        try
        {
            using var json = JsonDocument.Parse(body);

            if (json.RootElement.ValueKind == JsonValueKind.Object
                && json.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.String)
            {
                return error.GetString()!;
            }
        }
        catch (JsonException)
        {
            // Not JSON (e.g. a proxy's HTML error page); fall back to the raw body.
        }

        return body.Length > MaxErrorBodyLength ? $"{body[..MaxErrorBodyLength]}..." : body;
    }
}
