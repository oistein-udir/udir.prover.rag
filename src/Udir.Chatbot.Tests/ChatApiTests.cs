using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class ChatApiTests
{
    private const string ModelNotFoundMessage = "Ollama returned 404 (Not Found): model \"llama3.1:8b\" not found, try pulling it first";

    private static readonly UpstreamDependencyException ChatModelMissing =
        new(UpstreamDependency.OllamaChat, new HttpRequestException(ModelNotFoundMessage, null, HttpStatusCode.NotFound));

    private static readonly UpstreamDependencyException QdrantBadRequest =
        new(UpstreamDependency.Qdrant, new HttpRequestException("Vector dimension error", null, HttpStatusCode.BadRequest));

    private static readonly UpstreamDependencyException OllamaConnectionRefused =
        new(UpstreamDependency.OllamaChat, new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"));

    [Fact]
    public async Task PostChat_Success_StreamsTokensThenCamelCaseSources()
    {
        await using var factory = new ChatbotApiFactory(Environments.Development);
        factory.ChatService.Stream = _ => StubChatService.Tokens("Hei", " der");
        factory.ChatService.LastSources = [new SourceRef("np", "Nasjonale prøver", "https://www.udir.no/np", null, "nb", "page")];

        using var response = await PostChatAsync(factory, "Når starter NP?");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var events = ParseEvents(await response.Content.ReadAsStringAsync());
        Assert.Equal(["token", "token", "sources"], events.Select(item => item.Event));
        Assert.Equal("\"Hei\"", events[0].Data);
        Assert.Equal("\" der\"", events[1].Data);
        using var sources = JsonDocument.Parse(events[2].Data);
        var source = Assert.Single(sources.RootElement.EnumerateArray());
        Assert.Equal(["id", "title", "url", "path", "language", "type"], source.EnumerateObject().Select(property => property.Name));
        Assert.Equal("Nasjonale prøver", source.GetProperty("title").GetString());
    }

    [Fact]
    public async Task PostChat_ModelMissingBeforeFirstTokenInDevelopment_Returns503ProblemWithOperatorDetail()
    {
        await using var factory = new ChatbotApiFactory(Environments.Development);
        factory.ChatService.Stream = _ => StubChatService.TokensThenThrow(ChatModelMissing);

        using var response = await PostChatAsync(factory, "hei");

        var problem = await ReadProblemAsync(response, HttpStatusCode.ServiceUnavailable);
        Assert.Equal(UpstreamFailureCodes.OllamaModelMissing, problem.GetProperty("code").GetString());
        Assert.Equal("AI model not available", problem.GetProperty("title").GetString());
        Assert.Equal(
            $"Ollama model '{TestEndpoints.ChatModel}' is not available at {TestEndpoints.OllamaUrl}. Pull it with `docker compose exec ollama ollama pull {TestEndpoints.ChatModel}` (or `ollama pull {TestEndpoints.ChatModel}` for a host install).",
            problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task PostChat_ModelMissingBeforeFirstTokenInProduction_Returns503ProblemWithOperatorDetail()
    {
        await using var factory = new ChatbotApiFactory(Environments.Production);
        factory.ChatService.Stream = _ => StubChatService.TokensThenThrow(ChatModelMissing);

        using var response = await PostChatAsync(factory, "hei");

        var problem = await ReadProblemAsync(response, HttpStatusCode.ServiceUnavailable);
        Assert.Equal(UpstreamFailureCodes.OllamaModelMissing, problem.GetProperty("code").GetString());
        Assert.Equal(
            $"Ollama model '{TestEndpoints.ChatModel}' is not available at {TestEndpoints.OllamaUrl}. Pull it with `docker compose exec ollama ollama pull {TestEndpoints.ChatModel}` (or `ollama pull {TestEndpoints.ChatModel}` for a host install).",
            problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task PostChat_QdrantErrorBeforeFirstTokenInProduction_Returns502ProblemWithOperatorDetail()
    {
        await using var factory = new ChatbotApiFactory(Environments.Production);
        factory.ChatService.Stream = _ => StubChatService.TokensThenThrow(QdrantBadRequest);

        using var response = await PostChatAsync(factory, "hei");

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadGateway);
        Assert.Equal(UpstreamFailureCodes.QdrantError, problem.GetProperty("code").GetString());
        Assert.Equal("Knowledge base error", problem.GetProperty("title").GetString());
        Assert.Equal(
            $"Qdrant at {TestEndpoints.QdrantUrl} returned an error for collection '{TestEndpoints.Collection}': Vector dimension error",
            problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task PostChat_UnclassifiedFailureAfterFirstToken_Returns200WithFinalInternalErrorEvent()
    {
        await using var factory = new ChatbotApiFactory(Environments.Production);
        factory.ChatService.Stream = _ => StubChatService.TokensThenThrow(new InvalidOperationException("bug"), "Hei");

        using var response = await PostChatAsync(factory, "hei");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = ParseEvents(await response.Content.ReadAsStringAsync());
        Assert.Equal(["token", "error"], events.Select(item => item.Event));
        using var json = JsonDocument.Parse(events[1].Data);
        Assert.Equal(500, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(UpstreamFailureCodes.InternalError, json.RootElement.GetProperty("code").GetString());
        Assert.Equal("Unexpected error", json.RootElement.GetProperty("title").GetString());
        Assert.StartsWith($"{typeof(InvalidOperationException).FullName}: bug", json.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task PostChat_UpstreamFailureAfterFirstTokenInDevelopment_ErrorEventHasOperatorDetail()
    {
        await using var factory = new ChatbotApiFactory(Environments.Development);
        factory.ChatService.Stream = _ => StubChatService.TokensThenThrow(OllamaConnectionRefused, "Hei");

        using var response = await PostChatAsync(factory, "hei");

        var error = Assert.Single(ParseEvents(await response.Content.ReadAsStringAsync()), item => item.Event == "error");
        using var json = JsonDocument.Parse(error.Data);
        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(UpstreamFailureCodes.OllamaUnreachable, json.RootElement.GetProperty("code").GetString());
        Assert.Equal(
            $"Could not reach Ollama at {TestEndpoints.OllamaUrl}. Make sure Ollama is running (e.g. `docker compose up -d ollama`).",
            json.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task PostChat_UpstreamFailureAfterFirstTokenInProduction_ErrorEventHasOperatorDetail()
    {
        await using var factory = new ChatbotApiFactory(Environments.Production);
        factory.ChatService.Stream = _ => StubChatService.TokensThenThrow(OllamaConnectionRefused, "Hei");

        using var response = await PostChatAsync(factory, "hei");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = ParseEvents(await response.Content.ReadAsStringAsync());
        Assert.Equal(["token", "error"], events.Select(item => item.Event));
        using var json = JsonDocument.Parse(events[1].Data);
        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, json.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(UpstreamFailureCodes.OllamaUnreachable, json.RootElement.GetProperty("code").GetString());
        Assert.Equal(
            $"Could not reach Ollama at {TestEndpoints.OllamaUrl}. Make sure Ollama is running (e.g. `docker compose up -d ollama`).",
            json.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task PostChat_BlankMessage_Returns400ProblemWithMessageRequired()
    {
        await using var factory = new ChatbotApiFactory(Environments.Development);

        using var response = await PostChatAsync(factory, "   ");

        var problem = await ReadProblemAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("Message is required.", problem.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task PostChat_MalformedJson_Returns400Problem()
    {
        await using var factory = new ChatbotApiFactory(Environments.Development);
        using var client = factory.CreateClient();

        using var response = await client.PostAsync("/api/chat", new StringContent("{ not json", Encoding.UTF8, "application/json"));

        await ReadProblemAsync(response, HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task PostChat_UnhandledExceptionInProduction_Returns500ProblemWithFullDiagnostics()
    {
        await using var factory = new ChatbotApiFactory(Environments.Production);
        factory.ChatService.Stream = _ => StubChatService.TokensThenThrow(new InvalidOperationException("Something broke."));

        using var response = await PostChatAsync(factory, "hei");

        var problem = await ReadProblemAsync(response, HttpStatusCode.InternalServerError);
        var detail = problem.GetProperty("detail").GetString();
        Assert.StartsWith($"{typeof(InvalidOperationException).FullName}: Something broke.", detail);
        Assert.Contains(" at ", detail);
        Assert.Equal(typeof(InvalidOperationException).FullName, problem.GetProperty("exception").GetString());
        Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("stackTrace").GetString()));
    }

    private static async Task<HttpResponseMessage> PostChatAsync(ChatbotApiFactory factory, string message)
    {
        using var client = factory.CreateClient();

        return await client.PostAsJsonAsync("/api/chat", new { message });
    }

    private static async Task<JsonElement> ReadProblemAsync(HttpResponseMessage response, HttpStatusCode expectedStatus)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)expectedStatus, json.RootElement.GetProperty("status").GetInt32());

        return json.RootElement.Clone();
    }

    private static List<(string Event, string Data)> ParseEvents(string body) =>
        body.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => block.Split('\n'))
            .Select(lines => (lines.Single(line => line.StartsWith("event: ")).Substring(7), lines.Single(line => line.StartsWith("data: ")).Substring(6)))
            .ToList();
}
