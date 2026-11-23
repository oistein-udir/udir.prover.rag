using System.Net;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class RuntimeOptionsTests
{
    private const string SearchResultJson = """{"result":[]}""";

    [Fact]
    public async Task RetrieveAsync_UsesConfiguredTopK()
    {
        string? searchBody = null;
        var retriever = new Retriever(
            TestEndpoints.OllamaClient(_ => StubHttpHandler.Json("""{"model":"bge-m3","embeddings":[[0.1,0.2]]}""")),
            TestEndpoints.VectorStore(request =>
            {
                searchBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return StubHttpHandler.Json(SearchResultJson);
            }),
            new RuntimeOptions(TopK: 7));

        await retriever.RetrieveAsync("hei");

        Assert.Equal(7, JsonDocument.Parse(searchBody!).RootElement.GetProperty("limit").GetInt32());
    }

    [Fact]
    public async Task ChatOptions_AreSentAsOllamaOptionsAndKeepAlive()
    {
        string? chatBody = null;
        var client = TestEndpoints.OllamaClient(request =>
        {
            chatBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return StubHttpHandler.NdJson("""{"model":"llama3.1:8b","created_at":"2024-01-01T00:00:00Z","message":{"role":"assistant","content":"hei"},"done":true}""");
        }, TestEndpoints.ChatModel);

        await ((IChatClient)client).GetResponseAsync([new ChatMessage(ChatRole.User, "hei")], new RuntimeOptions().ToChatOptions());

        var root = JsonDocument.Parse(chatBody!).RootElement;
        Assert.Equal("-1m", root.GetProperty("keep_alive").GetString());
        Assert.Equal(4096, root.GetProperty("options").GetProperty("num_ctx").GetInt32());
        Assert.Equal(512, root.GetProperty("options").GetProperty("num_predict").GetInt32());
    }

    [Fact]
    public async Task EmbeddingOptions_SendKeepAlive()
    {
        string? embedBody = null;
        var client = TestEndpoints.OllamaClient(request =>
        {
            embedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return StubHttpHandler.Json("""{"model":"bge-m3","embeddings":[[0.1]]}""");
        }, TestEndpoints.EmbeddingModel);

        await ((IEmbeddingGenerator<string, Embedding<float>>)client).GenerateAsync(["hei"], new RuntimeOptions().ToEmbeddingOptions());

        Assert.Equal("-1m", JsonDocument.Parse(embedBody!).RootElement.GetProperty("keep_alive").GetString());
    }
    [Fact]
    public async Task NumericKeepAlive_IsSentAsSecondsDuration()
    {
        string? chatBody = null;
        var chatClient = TestEndpoints.OllamaClient(request =>
        {
            chatBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return StubHttpHandler.NdJson("""{"model":"llama3.1:8b","created_at":"2024-01-01T00:00:00Z","message":{"role":"assistant","content":"hei"},"done":true}""");
        }, TestEndpoints.ChatModel);
        string? embedBody = null;
        var embedClient = TestEndpoints.OllamaClient(request =>
        {
            embedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return StubHttpHandler.Json("""{"model":"bge-m3","embeddings":[[0.1]]}""");
        }, TestEndpoints.EmbeddingModel);
        var options = new RuntimeOptions(KeepAlive: "-1");

        await ((IChatClient)chatClient).GetResponseAsync([new ChatMessage(ChatRole.User, "hei")], options.ToChatOptions());
        await ((IEmbeddingGenerator<string, Embedding<float>>)embedClient).GenerateAsync(["hei"], options.ToEmbeddingOptions());

        var chatKeepAlive = JsonDocument.Parse(chatBody!).RootElement.GetProperty("keep_alive");
        var embedKeepAlive = JsonDocument.Parse(embedBody!).RootElement.GetProperty("keep_alive");
        Assert.Equal(JsonValueKind.String, chatKeepAlive.ValueKind);
        Assert.Equal("-1s", chatKeepAlive.GetString());
        Assert.Equal(JsonValueKind.String, embedKeepAlive.ValueKind);
        Assert.Equal("-1s", embedKeepAlive.GetString());
    }

    [Fact]
    public async Task DurationKeepAlive_IsSentAsString()
    {
        string? chatBody = null;
        var chatClient = TestEndpoints.OllamaClient(request =>
        {
            chatBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return StubHttpHandler.NdJson("""{"model":"llama3.1:8b","created_at":"2024-01-01T00:00:00Z","message":{"role":"assistant","content":"hei"},"done":true}""");
        }, TestEndpoints.ChatModel);
        string? embedBody = null;
        var embedClient = TestEndpoints.OllamaClient(request =>
        {
            embedBody = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return StubHttpHandler.Json("""{"model":"bge-m3","embeddings":[[0.1]]}""");
        }, TestEndpoints.EmbeddingModel);
        var options = new RuntimeOptions(KeepAlive: "24h");

        await ((IChatClient)chatClient).GetResponseAsync([new ChatMessage(ChatRole.User, "hei")], options.ToChatOptions());
        await ((IEmbeddingGenerator<string, Embedding<float>>)embedClient).GenerateAsync(["hei"], options.ToEmbeddingOptions());

        var chatKeepAlive = JsonDocument.Parse(chatBody!).RootElement.GetProperty("keep_alive");
        var embedKeepAlive = JsonDocument.Parse(embedBody!).RootElement.GetProperty("keep_alive");
        Assert.Equal(JsonValueKind.String, chatKeepAlive.ValueKind);
        Assert.Equal("24h", chatKeepAlive.GetString());
        Assert.Equal(JsonValueKind.String, embedKeepAlive.ValueKind);
        Assert.Equal("24h", embedKeepAlive.GetString());
    }
}
