namespace Udir.Chatbot.Core;

/// <summary>
/// Thrown when the configured vector collection does not exist in the vector store,
/// typically because the ingestion tool has not been run yet.
/// </summary>
public sealed class VectorCollectionNotFoundException(string collectionName, string storeUrl)
    : Exception(
        $"Vector collection '{collectionName}' does not exist in Qdrant at {storeUrl}. Run the ingestion tool to create and populate it."
    )
{
    public string CollectionName { get; } = collectionName;

    public string StoreUrl { get; } = storeUrl;
}

/// <summary>The external service a chat request depends on.</summary>
public enum UpstreamDependency
{
    OllamaEmbedding,
    OllamaChat,
    Qdrant,
}

/// <summary>
/// Wraps a failure raised while calling an external service so callers can tell which
/// service failed. The original exception is available as <see cref="Exception.InnerException"/>.
/// </summary>
public sealed class UpstreamDependencyException(UpstreamDependency dependency, Exception innerException)
    : Exception($"{dependency} call failed: {innerException.Message}", innerException)
{
    public UpstreamDependency Dependency { get; } = dependency;
}
