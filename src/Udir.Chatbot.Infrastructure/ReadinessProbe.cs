using OllamaSharp;
using Udir.Chatbot.Core;

namespace Udir.Chatbot.Infrastructure;

/// <summary>The outcome of one readiness check. <paramref name="Name"/> is one of <see cref="ReadinessProbe.Checks"/>.</summary>
public sealed record ReadinessCheck(string Name, bool IsHealthy, string Description);

/// <summary>The outcome of all readiness checks, in a fixed order.</summary>
public sealed record ReadinessReport(IReadOnlyList<ReadinessCheck> Checks)
{
    public bool IsReady => Checks.All(check => check.IsHealthy);
}

/// <summary>Checks that everything a chat request depends on is in place.</summary>
public interface IReadinessProbe
{
    /// <summary>
    /// Runs all checks. Failures are reported in the result, never thrown; only cancellation of
    /// <paramref name="cancellationToken"/> throws <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Checks that everything a chat request depends on is in place: Ollama is reachable and has the
/// chat and embedding models, and Qdrant is reachable and has the configured collection.
/// </summary>
public sealed class ReadinessProbe(IOllamaApiClient ollama, IVectorStore vectorStore, UpstreamEndpoints endpoints) : IReadinessProbe
{
    /// <summary>Names of the individual checks, in report order.</summary>
    public static class Checks
    {
        public const string Ollama = "ollama";
        public const string ChatModel = "chat-model";
        public const string EmbeddingModel = "embedding-model";
        public const string Qdrant = "qdrant";
        public const string Collection = "collection";
    }

    /// <summary>How long each service is given to answer before its check fails with "timed out".</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <inheritdoc />
    public async Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken = default)
    {
        var checks = await Task.WhenAll(CheckOllamaAsync(cancellationToken), CheckQdrantAsync(cancellationToken));

        return new ReadinessReport([.. checks.SelectMany(group => group)]);
    }

    private async Task<ReadinessCheck[]> CheckOllamaAsync(CancellationToken cancellationToken)
    {
        string[] installed;

        try
        {
            using var timeoutCts = CreateTimeout(cancellationToken);
            installed = await OllamaModelCatalog.ListModelNamesAsync(ollama, timeoutCts.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            const string skipped = "Not checked: Ollama could not be queried.";

            return
            [
                new(Checks.Ollama, false, $"Could not query Ollama. ({Describe(ex)})"),
                new(Checks.ChatModel, false, skipped),
                new(Checks.EmbeddingModel, false, skipped),
            ];
        }

        return
        [
            new(Checks.Ollama, true, "Ollama is reachable."),
            CheckModel(Checks.ChatModel, "Chat", endpoints.ChatModel, installed),
            CheckModel(Checks.EmbeddingModel, "Embedding", endpoints.EmbeddingModel, installed),
        ];
    }

    private async Task<ReadinessCheck[]> CheckQdrantAsync(CancellationToken cancellationToken)
    {
        bool doesCollectionExist;

        try
        {
            using var timeoutCts = CreateTimeout(cancellationToken);
            doesCollectionExist = await vectorStore.CollectionExistsAsync(timeoutCts.Token);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return
            [
                new(Checks.Qdrant, false, $"Could not query Qdrant. ({Describe(ex)})"),
                new(Checks.Collection, false, "Not checked: Qdrant could not be queried."),
            ];
        }

        return
        [
            new(Checks.Qdrant, true, "Qdrant is reachable."),
            doesCollectionExist
                ? new(Checks.Collection, true, $"Collection '{endpoints.Collection}' exists.")
                : new(Checks.Collection, false, $"Collection '{endpoints.Collection}' does not exist. Run the ingestion tool to create and populate it."),
        ];
    }

    private static ReadinessCheck CheckModel(string name, string kind, string model, string[] installed) =>
        OllamaModelCatalog.ContainsModel(installed, model)
            ? new(name, true, $"{kind} model '{model}' is installed.")
            : new(name, false, $"{kind} model '{model}' is not installed. Pull it with `docker compose exec ollama ollama pull {model}` (or `ollama pull {model}` for a host install).");

    private CancellationTokenSource CreateTimeout(CancellationToken cancellationToken)
    {
        var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(Timeout);

        return timeoutCts;
    }

    private static string Describe(Exception exception) =>
        exception is OperationCanceledException ? "timed out" : exception.Message;
}
