using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OllamaSharp;
using Udir.Chatbot.Core;

namespace Udir.Chatbot.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddChatbotInfrastructure(this IServiceCollection services, string ollamaUrl, string chatModel, string embeddingModel, string qdrantUrl, string collection)
    {
        var chatClient = new OllamaApiClient(new Uri(ollamaUrl), chatModel);
        var embeddingClient = new OllamaApiClient(new Uri(ollamaUrl), embeddingModel);
        services.AddSingleton<IChatClient>(chatClient);
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(embeddingClient);
        services.AddSingleton<IConfigurationAccessor>(new ConfigurationAccessor(collection));
        services.AddHttpClient<IVectorStore, QdrantVectorStore>(client => client.BaseAddress = new Uri(qdrantUrl));
        services.AddSingleton<IPiiScrubber, PiiScrubber>();
        services.AddSingleton<ITextChunker, TextChunker>();
        services.AddSingleton<IPromptBuilder, PromptBuilder>();
        services.AddScoped<IRetriever, Retriever>();
        services.AddScoped<IChatService, ChatService>();
        return services;
    }

    private sealed class ConfigurationAccessor(string collection) : IConfigurationAccessor
    {
        public string Collection { get; } = collection;
    }
}
