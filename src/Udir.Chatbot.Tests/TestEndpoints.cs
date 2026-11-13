using OllamaSharp;
using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Tests;

/// <summary>Endpoint names and factories shared by the upstream-failure tests.</summary>
internal static class TestEndpoints
{
    public const string OllamaUrl = "http://ollama.test:11434";
    public const string QdrantUrl = "http://qdrant.test:6333";
    public const string Collection = "udir-praver";
    public const string ChatModel = "llama3.1:8b";
    public const string EmbeddingModel = "bge-m3";

    public static readonly UpstreamEndpoints Endpoints = new(OllamaUrl, ChatModel, EmbeddingModel, QdrantUrl, Collection);

    public static QdrantVectorStore VectorStore(Func<HttpRequestMessage, HttpResponseMessage> respond) =>
        new(StubHttpHandler.Client(respond, QdrantUrl), new CollectionAccessor());

    /// <summary>
    /// An Ollama client wired like production (through <see cref="OllamaErrorDetailsHandler"/>) that sends
    /// its requests to <paramref name="respond"/>.
    /// </summary>
    public static OllamaApiClient OllamaClient(Func<HttpRequestMessage, HttpResponseMessage> respond, string model = "") =>
        new(
            new HttpClient(new OllamaErrorDetailsHandler { InnerHandler = new StubHttpHandler(respond) })
            {
                BaseAddress = new Uri(OllamaUrl),
            },
            model);

    private sealed class CollectionAccessor : IConfigurationAccessor
    {
        public string Collection => TestEndpoints.Collection;
    }
}
