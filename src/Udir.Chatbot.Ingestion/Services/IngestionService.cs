using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Udir.Chatbot.Core;
using Udir.Chatbot.Ingestion.Data;
using Udir.Chatbot.Ingestion.Helpers;

namespace Udir.Chatbot.Ingestion.Services;

/// <summary>Crawls or reads one job's source, then chunks, embeds and upserts it into the vector store.</summary>
public sealed class IngestionService(
    IConfiguration configuration,
    IOptions<IngestionSettings> options,
    ITextChunker chunker,
    IPiiScrubber scrubber,
    IEmbeddingGenerator<string, Embedding<float>> embeddings,
    IVectorStore vectorStore,
    ILogger<IngestionService> logger)
{
    private readonly IngestionSettings _settings = options.Value;

    /// <summary>Processes a job. Throws when the source yields nothing or a step fails.</summary>
    public async Task<(int Documents, int Chunks)> ProcessAsync(IngestionJob job, CancellationToken cancellationToken)
    {
        await EnsureEmbeddingModelAsync(cancellationToken);

        IReadOnlyList<IngestDocument> documents;

        if (job.SourceType == IngestionSourceType.Url)
        {
            documents = await CrawlingHelper.CrawlAsync([job.Source],
                                                        job.AllowedHost ?? _settings.AllowedHost,
                                                        !_settings.FollowLinks,
                                                        _settings.MaxPages);

            if (documents.Count == 0)
            {
                throw new InvalidOperationException($"No pages could be fetched from {job.Source}.");
            }
        }
        else
        {
            // Stored files carry unique names; use the original file name as the document title.
            documents =
            [
                .. (await CrawlingHelper.ReadFilesAsync(job.StoredFilePath!, scrubber))
                .Select(document => document with { Title = job.Source })
            ];

            if (documents.Count == 0)
            {
                throw new InvalidOperationException($"No readable text found in {job.Source}.");
            }
        }

        var documentCount = 0;
        var chunkCount = 0;

        foreach (var document in documents)
        {
            var source = new SourceRef(document.Path ?? document.Url ?? document.Title,
                                       document.Title,
                                       document.Url,
                                       document.Path,
                                       document.Language,
                                       document.Type);

            var parts = chunker.Chunk(document.Text);

            var chunks = parts
                .Select((text, index) => new DocumentChunk($"{source.Id}:{index}", text, source, index))
                .ToArray();

            var vectors = await embeddings.GenerateAsync(parts, cancellationToken: cancellationToken);

            await vectorStore.UpsertAsync(chunks,
                                          [.. vectors.Select(vector => vector.Vector.ToArray())],
                                          cancellationToken);

            documentCount++;
            chunkCount += chunks.Length;
            logger.LogInformation("Ingested {Chunks} chunks from {Title}", chunks.Length, document.Title);
        }

        return (documentCount, chunkCount);
    }

    private async Task EnsureEmbeddingModelAsync(CancellationToken cancellationToken)
    {
        var ollamaUrl = configuration["Ollama:BaseUrl"] ?? IngestionOptions.Defaults.Ollama;
        var embeddingModel = configuration["Ollama:EmbeddingModel"] ?? IngestionOptions.Defaults.EmbeddingModel;
        var error = new StringWriter();

        if (
            !await OllamaModelGuard.EnsureEmbeddingModelAvailableAsync(ollamaUrl,
                                                                       embeddingModel,
                                                                       _settings.PullMissing,
                                                                       new HttpClientHandler(),
                                                                       TextWriter.Null,
                                                                       error,
                                                                       cancellationToken)
        )
        {
            throw new InvalidOperationException(error.ToString().Trim());
        }
    }
}
