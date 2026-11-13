using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Udir.Chatbot.Api;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Tests;

/// <summary>
/// Hosts the API in memory with stubbed upstream dependencies: <see cref="ChatService"/> answers chat
/// requests, <see cref="ReadinessProbe"/> answers readiness checks, and the startup readiness check is
/// removed, so no test touches the network. Outside Development (where Auth:Disabled is not allowed),
/// every request is authenticated by a test scheme unless <paramref name="authenticateRequests"/> is
/// <c>false</c>, in which case the configured JWT bearer scheme rejects requests without a token.
/// </summary>
internal sealed class ChatbotApiFactory(
    string environment,
    IReadOnlyDictionary<string, string?>? settings = null,
    bool authenticateRequests = true) : WebApplicationFactory<Program>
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

            if (authenticateRequests && environment != Environments.Development)
            {
                services.AddAuthentication(TestAuthHandler.SchemeName)
                    .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
            }
        });
    }

    /// <summary>Authenticates every request as a fixed test user.</summary>
    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "Test";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "test-user")], SchemeName);

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
        }
    }
}
