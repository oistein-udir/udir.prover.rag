using System.Net;
using OllamaSharp;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class ReadinessProbeTests
{
    private const string BothModelsJson = """{"models":[{"name":"llama3.1:8b","model":"llama3.1:8b"},{"name":"bge-m3:latest","model":"bge-m3:latest"}]}""";
    private const string ChatModelOnlyJson = """{"models":[{"name":"llama3.1:8b","model":"llama3.1:8b"}]}""";
    private const string EmbeddingModelOnlyJson = """{"models":[{"name":"bge-m3:latest","model":"bge-m3:latest"}]}""";
    private const string CollectionJson = """{"result":{"status":"green"}}""";

    [Fact]
    public async Task CheckAsync_AllDependenciesPresent_IsReady()
    {
        var report = await CheckAsync(_ => StubHttpHandler.Json(BothModelsJson), _ => StubHttpHandler.Json(CollectionJson));

        Assert.True(report.IsReady);
        Assert.Equal(
            [ReadinessProbe.Checks.Ollama, ReadinessProbe.Checks.ChatModel, ReadinessProbe.Checks.EmbeddingModel, ReadinessProbe.Checks.Qdrant, ReadinessProbe.Checks.Collection],
            report.Checks.Select(check => check.Name));
    }

    [Fact]
    public async Task CheckAsync_OllamaUnreachable_ReportsOllamaAndBothModelsUnhealthy()
    {
        var report = await CheckAsync(_ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"), _ => StubHttpHandler.Json(CollectionJson));

        Assert.False(report.IsReady);
        Assert.Equal(
            [ReadinessProbe.Checks.Ollama, ReadinessProbe.Checks.ChatModel, ReadinessProbe.Checks.EmbeddingModel],
            report.Checks.Where(check => !check.IsHealthy).Select(check => check.Name));
        Assert.Equal("Could not query Ollama. (Connection refused)", Check(report, ReadinessProbe.Checks.Ollama).Description);
        Assert.Equal("Not checked: Ollama could not be queried.", Check(report, ReadinessProbe.Checks.ChatModel).Description);
    }

    [Fact]
    public async Task CheckAsync_ChatModelMissing_ReportsOnlyChatModelUnhealthy()
    {
        var report = await CheckAsync(_ => StubHttpHandler.Json(EmbeddingModelOnlyJson), _ => StubHttpHandler.Json(CollectionJson));

        Assert.False(report.IsReady);
        var unhealthy = Assert.Single(report.Checks, check => !check.IsHealthy);
        Assert.Equal(ReadinessProbe.Checks.ChatModel, unhealthy.Name);
        Assert.Equal(
            $"Chat model '{TestEndpoints.ChatModel}' is not installed. Pull it with `docker compose exec ollama ollama pull {TestEndpoints.ChatModel}` (or `ollama pull {TestEndpoints.ChatModel}` for a host install).",
            unhealthy.Description);
    }

    [Fact]
    public async Task CheckAsync_EmbeddingModelMissing_ReportsOnlyEmbeddingModelUnhealthy()
    {
        var report = await CheckAsync(_ => StubHttpHandler.Json(ChatModelOnlyJson), _ => StubHttpHandler.Json(CollectionJson));

        Assert.False(report.IsReady);
        var unhealthy = Assert.Single(report.Checks, check => !check.IsHealthy);
        Assert.Equal(ReadinessProbe.Checks.EmbeddingModel, unhealthy.Name);
        Assert.Equal(
            $"Embedding model '{TestEndpoints.EmbeddingModel}' is not installed. Pull it with `docker compose exec ollama ollama pull {TestEndpoints.EmbeddingModel}` (or `ollama pull {TestEndpoints.EmbeddingModel}` for a host install).",
            unhealthy.Description);
    }

    [Fact]
    public async Task CheckAsync_CollectionMissing_ReportsOnlyCollectionUnhealthy()
    {
        var report = await CheckAsync(_ => StubHttpHandler.Json(BothModelsJson), _ => StubHttpHandler.Json("{}", HttpStatusCode.NotFound));

        Assert.False(report.IsReady);
        var unhealthy = Assert.Single(report.Checks, check => !check.IsHealthy);
        Assert.Equal(ReadinessProbe.Checks.Collection, unhealthy.Name);
        Assert.Equal(
            $"Collection '{TestEndpoints.Collection}' does not exist. Run the ingestion tool to create and populate it.",
            unhealthy.Description);
    }

    [Fact]
    public async Task CheckAsync_QdrantUnreachable_ReportsQdrantAndCollectionUnhealthy()
    {
        var report = await CheckAsync(_ => StubHttpHandler.Json(BothModelsJson), _ => throw new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused"));

        Assert.False(report.IsReady);
        Assert.Equal(
            [ReadinessProbe.Checks.Qdrant, ReadinessProbe.Checks.Collection],
            report.Checks.Where(check => !check.IsHealthy).Select(check => check.Name));
        Assert.Equal("Could not query Qdrant. (Connection refused)", Check(report, ReadinessProbe.Checks.Qdrant).Description);
        Assert.Equal("Not checked: Qdrant could not be queried.", Check(report, ReadinessProbe.Checks.Collection).Description);
    }

    [Fact]
    public async Task CheckAsync_OllamaTooSlow_ReportsTimeout()
    {
        var probe = new ReadinessProbe(
            new OllamaApiClient(new HttpClient(new HangingHandler()) { BaseAddress = new Uri(TestEndpoints.OllamaUrl) }),
            TestEndpoints.VectorStore(_ => StubHttpHandler.Json(CollectionJson)),
            TestEndpoints.Endpoints)
        {
            Timeout = TimeSpan.FromMilliseconds(50),
        };

        var report = await probe.CheckAsync();

        Assert.False(Check(report, ReadinessProbe.Checks.Ollama).IsHealthy);
        Assert.Equal("Could not query Ollama. (timed out)", Check(report, ReadinessProbe.Checks.Ollama).Description);
    }

    [Fact]
    public async Task CheckAsync_QdrantTooSlow_ReportsTimeout()
    {
        var probe = new ReadinessProbe(
            TestEndpoints.OllamaClient(_ => StubHttpHandler.Json(BothModelsJson)),
            new HangingVectorStore(),
            TestEndpoints.Endpoints)
        {
            Timeout = TimeSpan.FromMilliseconds(50),
        };

        var report = await probe.CheckAsync();

        Assert.Equal(
            [ReadinessProbe.Checks.Qdrant, ReadinessProbe.Checks.Collection],
            report.Checks.Where(check => !check.IsHealthy).Select(check => check.Name));
        Assert.Equal("Could not query Qdrant. (timed out)", Check(report, ReadinessProbe.Checks.Qdrant).Description);
    }

    [Fact]
    public async Task CheckAsync_Cancelled_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CheckAsync(_ => StubHttpHandler.Json(BothModelsJson), _ => StubHttpHandler.Json(CollectionJson), cts.Token));
    }

    private static Task<ReadinessReport> CheckAsync(
        Func<HttpRequestMessage, HttpResponseMessage> ollama,
        Func<HttpRequestMessage, HttpResponseMessage> qdrant,
        CancellationToken cancellationToken = default) =>
        new ReadinessProbe(
            TestEndpoints.OllamaClient(ollama),
            TestEndpoints.VectorStore(qdrant),
            TestEndpoints.Endpoints).CheckAsync(cancellationToken);

    private static ReadinessCheck Check(ReadinessReport report, string name) =>
        Assert.Single(report.Checks, check => check.Name == name);

    /// <summary>Never answers; completes only when the request is cancelled.</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    /// <summary>Never answers; completes only when the request is cancelled.</summary>
    private sealed class HangingVectorStore : IVectorStore
    {
        public Task UpsertAsync(IReadOnlyList<DocumentChunk> chunks, IReadOnlyList<float[]> vectors, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RetrievedChunk>> SearchAsync(float[] vector, int limit, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("Unreachable.");
        }
    }
}
