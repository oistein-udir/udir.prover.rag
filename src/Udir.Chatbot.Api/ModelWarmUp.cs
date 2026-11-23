using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;
using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Api;

/// <summary>
/// Sends one tiny embedding and one tiny chat request in the background after startup so the models are
/// loaded before the first user request. Never blocks or stops the host.
/// </summary>
internal sealed class ModelWarmUp(
    IChatClient chatClient,
    IEmbeddingGenerator<string, Embedding<float>> embeddings,
    RuntimeOptions runtime,
    ILogger<ModelWarmUp> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!runtime.WarmUpOnStartup)
        {
            return;
        }

        // Let host startup continue before doing any network I/O.
        await Task.Yield();

        try
        {
            await embeddings.GenerateAsync(["warm-up"], runtime.ToEmbeddingOptions(), stoppingToken);
            await chatClient.GetResponseAsync(
                [new ChatMessage(ChatRole.User, "warm-up")],
                runtime.ToChatOptions().AddOllamaOption(OllamaOption.NumPredict, 1),
                stoppingToken);

            logger.LogInformation("Model warm-up finished.");
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
        catch (Exception ex)
        {
            // An unhandled exception in a BackgroundService stops the host by default; a warm-up must not do that.
            logger.LogWarning(ex, "Model warm-up failed; the first chat request may be slower.");
        }
    }
}
