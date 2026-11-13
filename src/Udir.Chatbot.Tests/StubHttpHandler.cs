using System.Net;
using System.Text;

namespace Udir.Chatbot.Tests;

/// <summary>An <see cref="HttpMessageHandler"/> that answers every request with <c>respond</c>.</summary>
internal sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<string> RequestedPaths { get; } = [];

    public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Text(string body, HttpStatusCode status) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    public static HttpResponseMessage NdJson(params string[] lines) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(string.Join('\n', lines) + "\n", Encoding.UTF8, "application/x-ndjson"),
        };

    public static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond, string baseAddress) =>
        new(new StubHttpHandler(respond)) { BaseAddress = new Uri(baseAddress) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequestedPaths.Add(request.RequestUri!.AbsolutePath);

        return Task.FromResult(respond(request));
    }
}
