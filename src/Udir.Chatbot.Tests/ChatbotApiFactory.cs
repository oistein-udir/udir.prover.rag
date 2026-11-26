using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Udir.Chatbot.Api;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Tests;

/// <summary>
/// Hosts the API in memory with stubbed upstream dependencies: <see cref="ChatService"/> answers chat
/// requests, <see cref="ReadinessProbe"/> answers readiness checks, and the startup readiness check is
/// removed, so no test touches the network.
/// </summary>
internal sealed class ChatbotApiFactory(
    string environment,
    IReadOnlyDictionary<string, string?>? settings = null) : WebApplicationFactory<Program>
{
    public StubChatService ChatService { get; } = new();

    public StubReadinessProbe ReadinessProbe { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("Ollama:BaseUrl", TestEndpoints.OllamaUrl);
        builder.UseSetting("Ollama:ChatModel", TestEndpoints.ChatModel);
        builder.UseSetting("Ollama:EmbeddingModel", TestEndpoints.EmbeddingModel);
        builder.UseSetting("Qdrant:Url", TestEndpoints.QdrantUrl);
        builder.UseSetting("Qdrant:Collection", TestEndpoints.Collection);

        foreach (var (key, value) in settings ?? new Dictionary<string, string?>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IChatService>();
            services.AddScoped<IChatService>(_ => ChatService);
            services.RemoveAll<IReadinessProbe>();
            services.AddSingleton<IReadinessProbe>(ReadinessProbe);
            services.Remove(services.Single(descriptor => descriptor.ImplementationType == typeof(StartupReadinessCheck)));
        });
    }
}
