using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;
using Udir.Chatbot.Ingestion.Helpers;

var argsMap = Args.Parse(args);
var chunker = new TextChunker();
var scrubber = new PiiScrubber();
var services = new ServiceCollection();

var ollamaUrl = argsMap.GetValueOrDefault(IngestionOptions.Keys.Ollama, IngestionOptions.Defaults.Ollama);
var embeddingModel = argsMap.GetValueOrDefault(
    IngestionOptions.Keys.EmbeddingModel,
    IngestionOptions.Defaults.EmbeddingModel
);

if (
    !await OllamaModelGuard.EnsureEmbeddingModelAvailableAsync(
        ollamaUrl,
        embeddingModel,
        argsMap.IsFlagSet(IngestionOptions.Keys.PullMissing)
    )
)
{
    return 1;
}

services.AddChatbotInfrastructure(
    ollamaUrl,
    argsMap.GetValueOrDefault(IngestionOptions.Keys.ChatModel, IngestionOptions.Defaults.ChatModel),
    embeddingModel,
    argsMap.GetValueOrDefault(IngestionOptions.Keys.Qdrant, IngestionOptions.Defaults.Qdrant),
    argsMap.GetValueOrDefault(IngestionOptions.Keys.Collection, IngestionOptions.Defaults.Collection)
);

await using var provider = services.BuildServiceProvider();

var vectorStore = provider.GetRequiredService<IVectorStore>();

var embeddings = provider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();

var documents = new List<IngestDocument>();

if (argsMap.TryGetValue(IngestionOptions.Keys.Urls, out var seeds))
{
    documents.AddRange(
        await CrawlingHelper.CrawlAsync(
            seeds.Split(separator: ',', StringSplitOptions.RemoveEmptyEntries),
            argsMap.GetValueOrDefault(IngestionOptions.Keys.AllowedHost, IngestionOptions.Defaults.AllowedHost),
            toplevelOnly: true
        )
    );
}

if (argsMap.TryGetValue(IngestionOptions.Keys.Path, out var path))
{
    documents.AddRange(await CrawlingHelper.ReadFilesAsync(path, scrubber));
}

foreach (var document in documents)
{
    var source = new SourceRef(
        document.Path ?? document.Url ?? document.Title,
        document.Title,
        document.Url,
        document.Path,
        document.Language,
        document.Type
    );

    var parts = chunker.Chunk(document.Text);

    var chunks = parts
        .Select((text, index) => new DocumentChunk($"{source.Id}:{index}", text, source, index))
        .ToArray();

    var vectors = await embeddings.GenerateAsync(parts);

    await vectorStore.UpsertAsync(
        chunks,
        vectors.Select(vector => vector.Vector.ToArray()).ToArray()
    );

    Console.WriteLine($"Ingested {chunks.Length} chunks from {document.Title}");
}

return 0;
