namespace Udir.Chatbot.Core;

public interface IVectorStore
{
    Task UpsertAsync(IReadOnlyList<DocumentChunk> chunks, IReadOnlyList<float[]> vectors, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<RetrievedChunk>> SearchAsync(float[] vector, int limit, CancellationToken cancellationToken = default);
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
