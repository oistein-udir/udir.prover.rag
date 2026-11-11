using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Udir.Chatbot.Core;

namespace Udir.Chatbot.Infrastructure;

public sealed class Retriever(IEmbeddingGenerator<string, Embedding<float>> embeddings, IVectorStore vectorStore) : IRetriever
{
    public async Task<IReadOnlyList<RetrievedChunk>> RetrieveAsync(string query, CancellationToken cancellationToken = default)
    {
        var result = await embeddings.GenerateAsync([query], cancellationToken: cancellationToken);

        return await vectorStore.SearchAsync(result[0].Vector.ToArray(), limit: 5, cancellationToken);
    }
}

public sealed class ChatService(IChatClient chatClient, IRetriever retriever, IPromptBuilder promptBuilder, IPiiScrubber scrubber) : IChatService
{
    public IReadOnlyList<SourceRef> LastSources { get; private set; } = [];

    public async IAsyncEnumerable<string> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var safeInput = scrubber.Scrub(request.Message);
        var context = await retriever.RetrieveAsync(safeInput, cancellationToken);
        LastSources = context.Select(item => item.Chunk.Source).DistinctBy(source => source.Id).ToArray();
        var prompt = promptBuilder.Build(safeInput, context, request.Language);

        await foreach (var update in chatClient.GetStreamingResponseAsync([new ChatMessage(ChatRole.System, prompt)], cancellationToken: cancellationToken))
        {
            if (!string.IsNullOrEmpty(update.Text))
            {
                yield return update.Text;
            }
        }
    }
}
