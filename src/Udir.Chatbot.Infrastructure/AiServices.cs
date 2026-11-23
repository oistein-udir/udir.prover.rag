using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Udir.Chatbot.Core;

namespace Udir.Chatbot.Infrastructure;

public sealed class Retriever(IEmbeddingGenerator<string, Embedding<float>> embeddings, IVectorStore vectorStore, RuntimeOptions? runtime = null) : IRetriever
{
    private readonly RuntimeOptions _runtime = runtime ?? new RuntimeOptions();

    public async Task<IReadOnlyList<RetrievedChunk>> RetrieveAsync(string query, CancellationToken cancellationToken = default)
    {
        GeneratedEmbeddings<Embedding<float>> queryEmbedding;

        try
        {
            queryEmbedding = await embeddings.GenerateAsync([query], _runtime.ToEmbeddingOptions(), cancellationToken);
        }
        catch (Exception ex) when (UpstreamErrorClassifier.ShouldWrap(ex, cancellationToken))
        {
            throw new UpstreamDependencyException(UpstreamDependency.OllamaEmbedding, ex);
        }

        try
        {
            return await vectorStore.SearchAsync(queryEmbedding[0].Vector.ToArray(), limit: _runtime.TopK, cancellationToken);
        }
        catch (Exception ex) when (UpstreamErrorClassifier.ShouldWrap(ex, cancellationToken))
        {
            throw new UpstreamDependencyException(UpstreamDependency.Qdrant, ex);
        }
    }
}

public sealed class ChatService(IChatClient chatClient, IRetriever retriever, IPromptBuilder promptBuilder, IPiiScrubber scrubber, RuntimeOptions? runtime = null) : IChatService
{
    private readonly RuntimeOptions _runtime = runtime ?? new RuntimeOptions();

    public IReadOnlyList<SourceRef> LastSources { get; private set; } = [];

    public async IAsyncEnumerable<string> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var safeInput = scrubber.Scrub(request.Message);
        var context = await retriever.RetrieveAsync(safeInput, cancellationToken);
        LastSources = context.Select(item => item.Chunk.Source).DistinctBy(source => source.Id).ToArray();
        var prompt = promptBuilder.Build(safeInput, context, request.Language);

        var updates = chatClient.GetStreamingResponseAsync([new ChatMessage(ChatRole.System, prompt)], _runtime.ToChatOptions(), cancellationToken);
        await using var enumerator = updates.GetAsyncEnumerator(cancellationToken);

        // C# does not allow yield inside a try block with a catch clause, so failures are wrapped in MoveNextOrWrapAsync.
        while (await MoveNextOrWrapAsync(enumerator, cancellationToken))
        {
            var text = enumerator.Current.Text;

            if (!string.IsNullOrEmpty(text))
            {
                yield return text;
            }
        }
    }

    private static async Task<bool> MoveNextOrWrapAsync(IAsyncEnumerator<ChatResponseUpdate> enumerator, CancellationToken cancellationToken)
    {
        try
        {
            return await enumerator.MoveNextAsync();
        }
        catch (Exception ex) when (UpstreamErrorClassifier.ShouldWrap(ex, cancellationToken))
        {
            throw new UpstreamDependencyException(UpstreamDependency.OllamaChat, ex);
        }
    }
}
