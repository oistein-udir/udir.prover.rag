using Microsoft.Extensions.DependencyInjection;
using OllamaSharp;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class DependencyInjectionTests
{
    [Fact]
    public void AddChatbotInfrastructure_ReadinessDependencies_AreResolvable()
    {
        using var services = new ServiceCollection()
            .AddChatbotInfrastructure(TestEndpoints.OllamaUrl, TestEndpoints.ChatModel, TestEndpoints.EmbeddingModel, TestEndpoints.QdrantUrl, TestEndpoints.Collection)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        using var scope = services.CreateScope();

        Assert.IsType<ReadinessProbe>(scope.ServiceProvider.GetRequiredService<IReadinessProbe>());
        Assert.Equal(TestEndpoints.ChatModel, Assert.IsType<OllamaApiClient>(scope.ServiceProvider.GetRequiredService<IOllamaApiClient>()).SelectedModel);
        Assert.Equal(TestEndpoints.Endpoints, scope.ServiceProvider.GetRequiredService<UpstreamEndpoints>());
    }
}
