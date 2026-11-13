using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using OllamaSharp;
using Udir.Chatbot.Core;

namespace Udir.Chatbot.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddChatbotInfrastructure(this IServiceCollection services, string ollamaUrl, string chatModel, string embeddingModel, string qdrantUrl, string collection)
    {
        // One HttpClient for both models; OllamaErrorDetailsHandler adds Ollama's error message to failures.
        var ollamaHttpClient = new HttpClient(new OllamaErrorDetailsHandler { InnerHandler = new HttpClientHandler() })
        {
            BaseAddress = new Uri(ollamaUrl),
        };
        var chatClient = new OllamaApiClient(ollamaHttpClient, chatModel);
        var embeddingClient = new OllamaApiClient(ollamaHttpClient, embeddingModel);
        services.AddSingleton<IChatClient>(chatClient);
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(embeddingClient);
        services.AddSingleton<IOllamaApiClient>(chatClient);
        services.AddSingleton(new UpstreamEndpoints(ollamaUrl, chatModel, embeddingModel, qdrantUrl, collection));
        services.AddSingleton<IConfigurationAccessor>(new ConfigurationAccessor(collection));
        services.AddHttpClient<IVectorStore, QdrantVectorStore>(client => client.BaseAddress = new Uri(qdrantUrl));
        services.AddSingleton<IPiiScrubber, PiiScrubber>();
        services.AddSingleton<ITextChunker, TextChunker>();
        services.AddSingleton<IPromptBuilder, PromptBuilder>();
        services.AddScoped<IRetriever, Retriever>();
        services.AddScoped<IChatService, ChatService>();
        services.AddTransient<IReadinessProbe, ReadinessProbe>();

        return services;
    }

    private sealed class ConfigurationAccessor(string collection) : IConfigurationAccessor
    {
        public string Collection { get; } = collection;
    }
}
