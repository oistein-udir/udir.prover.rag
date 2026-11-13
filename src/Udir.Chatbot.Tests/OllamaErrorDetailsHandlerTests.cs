using System.Net;
using OllamaSharp.Models.Exceptions;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class OllamaErrorDetailsHandlerTests
{
    [Fact]
    public async Task SendAsync_NotFoundWithJsonError_ThrowsHttpRequestExceptionWithOllamaError()
    {
        using var client = Client(_ => StubHttpHandler.Json("""{"error":"model \"x\" not found, try pulling it first"}""", HttpStatusCode.NotFound));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/api/chat"));

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("Ollama returned 404 (Not Found): model \"x\" not found, try pulling it first", exception.Message);
    }

    [Fact]
    public async Task SendAsync_ServerErrorWithPlainBody_ThrowsHttpRequestExceptionWithBody()
    {
        using var client = Client(_ => StubHttpHandler.Text("upstream exploded", HttpStatusCode.InternalServerError));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/api/chat"));

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Equal("Ollama returned 500 (Internal Server Error): upstream exploded", exception.Message);
    }

    [Fact]
    public async Task SendAsync_EmptyBody_ThrowsHttpRequestExceptionSayingBodyIsEmpty()
    {
        using var client = Client(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/api/tags"));

        Assert.Equal("Ollama returned 404 (Not Found): (empty response body)", exception.Message);
    }

    [Fact]
    public async Task SendAsync_LongBody_TruncatesTo500CharactersWithEllipsis()
    {
        var body = new string('x', 600);
        using var client = Client(_ => StubHttpHandler.Text(body, HttpStatusCode.BadGateway));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/api/chat"));

        Assert.EndsWith($": {new string('x', 500)}...", exception.Message);
    }

    [Fact]
    public async Task SendAsync_Success_ReturnsResponse()
    {
        using var client = Client(_ => StubHttpHandler.Json("""{"models":[]}"""));

        using var response = await client.GetAsync("/api/tags");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task SendAsync_BadRequest_LeavesErrorToOllamaSharp()
    {
        var ollama = TestEndpoints.OllamaClient(_ => StubHttpHandler.Json("""{"error":"invalid model name"}""", HttpStatusCode.BadRequest));

        var exception = await Assert.ThrowsAsync<OllamaException>(() => ollama.ListLocalModelsAsync());

        Assert.Equal("invalid model name", exception.Message);
    }

    private static HttpClient Client(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(new OllamaErrorDetailsHandler { InnerHandler = new StubHttpHandler(respond) }) { BaseAddress = new Uri(TestEndpoints.OllamaUrl) };
}
