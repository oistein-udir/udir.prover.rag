namespace Udir.Chatbot.Core;

public interface IVectorStore
{
    Task UpsertAsync(IReadOnlyList<DocumentChunk> chunks, IReadOnlyList<float[]> vectors, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns up to <paramref name="limit"/> chunks from the configured collection, most similar to
    /// <paramref name="vector"/> first.
    /// </summary>
    /// <exception cref="VectorCollectionNotFoundException">The configured collection does not exist.</exception>
    /// <exception cref="HttpRequestException">
    /// The store cannot be reached or answers with an unexpected status.
    /// </exception>
    Task<IReadOnlyList<RetrievedChunk>> SearchAsync(float[] vector, int limit, CancellationToken cancellationToken = default);

    /// <summary>Returns whether the configured collection exists.</summary>
    /// <exception cref="HttpRequestException">
    /// The store cannot be reached or answers with a status other than success or 404 Not Found.
    /// </exception>
    Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default);
}

public interface IRetriever
{
    Task<IReadOnlyList<RetrievedChunk>> RetrieveAsync(string query, CancellationToken cancellationToken = default);
}

public interface IChatService
{
    IReadOnlyList<SourceRef> LastSources { get; }

    IAsyncEnumerable<string> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default);
}

public interface IPiiScrubber
{
    string Scrub(string text);
}

public interface ITextChunker
{
    IReadOnlyList<string> Chunk(string text);
}

public interface IPromptBuilder
{
    string Build(string question, IReadOnlyList<RetrievedChunk> context, string language);
}
