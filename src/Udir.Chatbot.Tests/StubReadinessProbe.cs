using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Tests;

/// <summary>An <see cref="IReadinessProbe"/> that answers with <see cref="Report"/> (or <see cref="Check"/>) and counts its calls.</summary>
internal sealed class StubReadinessProbe : IReadinessProbe
{
    private int _callCount;

    public static ReadinessReport ReadyReport { get; } = new(
    [
        new(ReadinessProbe.Checks.Ollama, true, "Ollama is reachable."),
        new(ReadinessProbe.Checks.ChatModel, true, $"Chat model '{TestEndpoints.ChatModel}' is installed."),
        new(ReadinessProbe.Checks.EmbeddingModel, true, $"Embedding model '{TestEndpoints.EmbeddingModel}' is installed."),
        new(ReadinessProbe.Checks.Qdrant, true, "Qdrant is reachable."),
        new(ReadinessProbe.Checks.Collection, true, $"Collection '{TestEndpoints.Collection}' exists."),
    ]);

    public static ReadinessReport CollectionMissingReport { get; } = new(
    [
        .. ReadyReport.Checks.Where(check => check.Name != ReadinessProbe.Checks.Collection),
        new(ReadinessProbe.Checks.Collection, false, $"Collection '{TestEndpoints.Collection}' does not exist. Run the ingestion tool to create and populate it."),
    ]);

    /// <summary>The report returned when <see cref="Check"/> is not set.</summary>
    public ReadinessReport Report { get; set; } = ReadyReport;

    /// <summary>When set, replaces <see cref="Report"/> as the behaviour of <see cref="CheckAsync"/>.</summary>
    public Func<CancellationToken, Task<ReadinessReport>>? Check { get; set; }

    public int CallCount => Volatile.Read(ref _callCount);

    public Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _callCount);

        return Check?.Invoke(cancellationToken) ?? Task.FromResult(Report);
    }
}
