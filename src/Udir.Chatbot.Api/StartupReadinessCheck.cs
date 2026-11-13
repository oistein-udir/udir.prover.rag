using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Api;

/// <summary>
/// Runs the readiness checks once in the background after startup and logs a warning for each
/// failing check. Never blocks or stops the host.
/// </summary>
internal sealed class StartupReadinessCheck(
    IServiceScopeFactory scopeFactory,
    UpstreamEndpoints endpoints,
    ILogger<StartupReadinessCheck> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Let host startup continue before doing any network I/O.
        await Task.Yield();

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var report = await scope.ServiceProvider.GetRequiredService<IReadinessProbe>().CheckAsync(stoppingToken);

            if (report.IsReady)
            {
                logger.LogInformation(
                    "Readiness check passed: Ollama at {OllamaUrl} has models '{ChatModel}' and '{EmbeddingModel}', and Qdrant at {QdrantUrl} has collection '{Collection}'.",
                    endpoints.OllamaUrl, endpoints.ChatModel, endpoints.EmbeddingModel, endpoints.QdrantUrl, endpoints.Collection);
                return;
            }

            foreach (var check in report.Checks.Where(check => !check.IsHealthy))
            {
                logger.LogWarning(
                    "Readiness check '{Check}' failed: {Description} (Ollama: {OllamaUrl}, Qdrant: {QdrantUrl}). Chat requests will fail until this is fixed; see GET /health/ready.",
                    check.Name, check.Description, endpoints.OllamaUrl, endpoints.QdrantUrl);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
        catch (Exception ex)
        {
            // An unhandled exception in a BackgroundService stops the host by default; a diagnostic must not do that.
            logger.LogWarning(ex, "Readiness check at startup failed unexpectedly.");
        }
    }
}
