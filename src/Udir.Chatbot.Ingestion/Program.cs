using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;
using Udir.Chatbot.Ingestion.Helpers;

var argsMap = Args.Parse(args);
var chunker = new TextChunker();
var scrubber = new PiiScrubber();
var services = new ServiceCollection();

services.AddChatbotInfrastructure(argsMap.GetValueOrDefault("ollama", "http://localhost:11434"),
                                  argsMap.GetValueOrDefault("chat-model", "llama3.1:8b"),
                                  argsMap.GetValueOrDefault("embedding-model", "bge-m3"),
                                  argsMap.GetValueOrDefault("qdrant", "http://localhost:6333"),
                                  argsMap.GetValueOrDefault("collection", "udir-praver"));

await using var provider = services.BuildServiceProvider();
var vectorStore = provider.GetRequiredService<IVectorStore>();

var embeddings = provider
    .GetRequiredService<
        IEmbeddingGenerator<string, Embedding<float>>>();

var documents = new List<IngestDocument>();

if (argsMap.TryGetValue("urls", out var seeds))
{
    documents.AddRange(await CrawlingHelper.CrawlAsync(seeds.Split(separator: ',', StringSplitOptions.RemoveEmptyEntries),
                                                       argsMap.GetValueOrDefault("allowed-host", "udir.no")));
}

if (argsMap.TryGetValue("path", out var path))
{
    documents.AddRange(await CrawlingHelper.ReadFilesAsync(path, scrubber));
}

foreach (var document in documents)
{
    var source = new SourceRef(document.Path ?? document.Url ?? document.Title, document.Title, document.Url,
                               document.Path, document.Language, document.Type);

    var parts = chunker.Chunk(document.Text);

    var chunks = parts.Select((text, index) => new DocumentChunk($"{source.Id}:{index}", text, source, index))
        .ToArray();

    var vectors = await embeddings.GenerateAsync(parts);
    await vectorStore.UpsertAsync(chunks, vectors.Select(vector => vector.Vector.ToArray()).ToArray());
    Console.WriteLine($"Ingested {chunks.Length} chunks from {document.Title}");
}

internal static class Args
{
    public static Dictionary<string, string> Parse(string[] values)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index + 1 < values.Length; index += 2)
        {
            result[values[index].TrimStart('-')] = values[index + 1];
        }

        return result;
    }
}
