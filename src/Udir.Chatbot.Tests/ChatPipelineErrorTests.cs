using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;
using Xunit;
using AiChatResponse = Microsoft.Extensions.AI.ChatResponse;

namespace Udir.Chatbot.Tests;

public sealed class ChatPipelineErrorTests
{
    private const string ModelNotFoundJson = """{"error":"model \"x\" not found, try pulling it first"}""";
    private const string EmbeddingJson = """{"model":"bge-m3","embeddings":[[0.1,0.2]]}""";
    private const string SearchResultJson = """{"result":[]}""";

    [Fact]
    public async Task RetrieveAsync_EmbeddingModelMissing_ThrowsWrappedOllamaEmbeddingFailure()
    {
        var retriever = Retriever(_ => StubHttpHandler.Json(ModelNotFoundJson, HttpStatusCode.NotFound), _ => throw new InvalidOperationException("Qdrant not expected."));

        var exception = await Assert.ThrowsAsync<UpstreamDependencyException>(() => retriever.RetrieveAsync("hei"));

        Assert.Equal(UpstreamDependency.OllamaEmbedding, exception.Dependency);
        Assert.Equal(UpstreamFailureCodes.OllamaModelMissing, UpstreamErrorClassifier.Classify(exception, TestEndpoints.Endpoints)?.Code);
    }

    [Fact]
    public async Task RetrieveAsync_CollectionMissing_ThrowsVectorCollectionNotFoundExceptionUnwrapped()
    {
        var retriever = Retriever(_ => StubHttpHandler.Json(EmbeddingJson), _ => StubHttpHandler.Json("{}", HttpStatusCode.NotFound));

        await Assert.ThrowsAsync<VectorCollectionNotFoundException>(() => retriever.RetrieveAsync("hei"));
    }

    [Fact]
    public async Task RetrieveAsync_QdrantUnreachable_ThrowsWrappedQdrantFailure()
    {
        var retriever = Retriever(_ => StubHttpHandler.Json(EmbeddingJson), _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"));

        var exception = await Assert.ThrowsAsync<UpstreamDependencyException>(() => retriever.RetrieveAsync("hei"));

        Assert.Equal(UpstreamDependency.Qdrant, exception.Dependency);
        Assert.Equal(UpstreamFailureCodes.QdrantUnreachable, UpstreamErrorClassifier.Classify(exception, TestEndpoints.Endpoints)?.Code);
    }

    [Fact]
    public async Task RetrieveAsync_Cancelled_ThrowsOperationCanceledExceptionUnwrapped()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var retriever = Retriever(_ => StubHttpHandler.Json(EmbeddingJson), _ => StubHttpHandler.Json(SearchResultJson));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => retriever.RetrieveAsync("hei", cts.Token));
    }

    [Fact]
    public async Task StreamAsync_ChatModelMissing_ThrowsWrappedOllamaChatFailure()
    {
        var chatClient = TestEndpoints.OllamaClient(_ => StubHttpHandler.Json(ModelNotFoundJson, HttpStatusCode.NotFound), TestEndpoints.ChatModel);
        var service = new ChatService(chatClient, new EmptyRetriever(), new PromptBuilder());

        var exception = await Assert.ThrowsAsync<UpstreamDependencyException>(() => DrainAsync(service.StreamAsync(new ChatRequest("hei"))));

        Assert.Equal(UpstreamDependency.OllamaChat, exception.Dependency);
        Assert.Equal(UpstreamFailureCodes.OllamaModelMissing, UpstreamErrorClassifier.Classify(exception, TestEndpoints.Endpoints)?.Code);
    }

    [Fact]
    public async Task StreamAsync_OllamaUrlAnswers404WithoutModelError_ClassifiedAsOllamaError()
    {
        var chatClient = TestEndpoints.OllamaClient(_ => StubHttpHandler.Text("404 page not found", HttpStatusCode.NotFound), TestEndpoints.ChatModel);
        var service = new ChatService(chatClient, new EmptyRetriever(), new PromptBuilder());

        var exception = await Assert.ThrowsAsync<UpstreamDependencyException>(() => DrainAsync(service.StreamAsync(new ChatRequest("hei"))));

        var failure = UpstreamErrorClassifier.Classify(exception, TestEndpoints.Endpoints);
        Assert.Equal(UpstreamFailureCodes.OllamaError, failure?.Code);
        Assert.Equal((int)HttpStatusCode.BadGateway, failure?.Status);
    }

    [Fact]
    public async Task StreamAsync_FailureAfterFirstToken_ThrowsWrappedOllamaChatFailure()
    {
        var service = new ChatService(
            new ScriptedChatClient((_, _) => FailAfterFirstTokenAsync(new HttpRequestException(HttpRequestError.ConnectionError, "Connection reset"))),
            new EmptyRetriever(),
            new PromptBuilder());
        var tokens = new List<string>();

        var exception = await Assert.ThrowsAsync<UpstreamDependencyException>(() => DrainAsync(service.StreamAsync(new ChatRequest("hei")), tokens));

        Assert.Equal(["Hei"], tokens);
        Assert.Equal(UpstreamDependency.OllamaChat, exception.Dependency);
        Assert.IsType<HttpRequestException>(exception.InnerException);
        Assert.Equal(UpstreamFailureCodes.OllamaUnreachable, UpstreamErrorClassifier.Classify(exception, TestEndpoints.Endpoints)?.Code);
    }

    [Fact]
    public async Task StreamAsync_SensitiveLookingInput_ReachesRetrieverUnchanged()
    {
        const string message = "12345678901 ola@example.no +47 123 45 678";
        var retriever = new RecordingRetriever();
        var service = new ChatService(
            new ScriptedChatClient((_, _) => SingleTokenAsync("Hei")),
            retriever,
            new PromptBuilder());

        await DrainAsync(service.StreamAsync(new ChatRequest(message)));

        Assert.Equal(message, Assert.Single(retriever.Queries));
    }

    [Fact]
    public async Task StreamAsync_CancelledAfterFirstToken_ThrowsOperationCanceledExceptionUnwrapped()
    {
        using var cts = new CancellationTokenSource();
        var service = new ChatService(
            new ScriptedChatClient((_, cancellationToken) => CancelAfterFirstTokenAsync(cts, cancellationToken)),
            new EmptyRetriever(),
            new PromptBuilder());

        // ThrowsAnyAsync fails for an UpstreamDependencyException, which does not derive from OperationCanceledException.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DrainAsync(service.StreamAsync(new ChatRequest("hei"), cts.Token)));
    }

    private static async Task DrainAsync(IAsyncEnumerable<string> tokens, List<string>? received = null)
    {
        await foreach (var token in tokens)
        {
            received?.Add(token);
        }
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> FailAfterFirstTokenAsync(Exception failure)
    {
        yield return new ChatResponseUpdate(ChatRole.Assistant, "Hei");
        await Task.Yield();

        throw failure;
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> SingleTokenAsync(string token)
    {
        yield return new ChatResponseUpdate(ChatRole.Assistant, token);
        await Task.Yield();
    }

    private static async IAsyncEnumerable<ChatResponseUpdate> CancelAfterFirstTokenAsync(
        CancellationTokenSource cts,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new ChatResponseUpdate(ChatRole.Assistant, "Hei");
        await cts.CancelAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private static Retriever Retriever(
        Func<HttpRequestMessage, HttpResponseMessage> ollama,
        Func<HttpRequestMessage, HttpResponseMessage> qdrant) =>
        new(TestEndpoints.OllamaClient(ollama, TestEndpoints.EmbeddingModel), TestEndpoints.VectorStore(qdrant));

    private sealed class RecordingRetriever : IRetriever
    {
        public List<string> Queries { get; } = [];

        public Task<IReadOnlyList<RetrievedChunk>> RetrieveAsync(string query, CancellationToken cancellationToken = default)
        {
            Queries.Add(query);

            return Task.FromResult<IReadOnlyList<RetrievedChunk>>([]);
        }
    }

    private sealed class EmptyRetriever : IRetriever
    {
        public Task<IReadOnlyList<RetrievedChunk>> RetrieveAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RetrievedChunk>>([]);
    }

    /// <summary>An <see cref="IChatClient"/> whose streaming response is produced by <c>stream</c>.</summary>
    private sealed class ScriptedChatClient(
        Func<IEnumerable<ChatMessage>, CancellationToken, IAsyncEnumerable<ChatResponseUpdate>> stream) : IChatClient
    {
        public Task<AiChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            stream(messages, cancellationToken);

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
