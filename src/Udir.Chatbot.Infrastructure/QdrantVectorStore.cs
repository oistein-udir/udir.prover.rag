using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Udir.Chatbot.Core;

namespace Udir.Chatbot.Infrastructure;

public sealed class QdrantVectorStore(HttpClient httpClient, IConfigurationAccessor configuration) : IVectorStore
{
    private const int MaxErrorBodyLength = 500;
    private readonly string _collection = configuration.Collection;

    private string StoreUrl => httpClient.BaseAddress?.ToString().TrimEnd('/') ?? "(unknown URL)";

    public async Task UpsertAsync(IReadOnlyList<DocumentChunk> chunks, IReadOnlyList<float[]> vectors, CancellationToken cancellationToken = default)
    {
        if (chunks.Count != vectors.Count)
        {
            throw new ArgumentException("Each chunk must have a corresponding vector.");
        }

        if (chunks.Count == 0)
        {
            return;
        }

        var firstVector = vectors[0];
        var collection = await httpClient.GetAsync($"/collections/{_collection}", cancellationToken);

        if (!collection.IsSuccessStatusCode)
        {
            var create = await httpClient.PutAsJsonAsync($"/collections/{_collection}", new
            {
                vectors = new
                {
                    size = firstVector.Length,
                    distance = "Cosine"
                }
            }, cancellationToken);

            create.EnsureSuccessStatusCode();
        }

        var points = chunks.Select((chunk, index) => new
        {
            id = Guid.TryParse(chunk.Id, out var id) ? id : GuidUtility.Create(chunk.Id),
            vector = vectors[index],
            payload = new
            {
                text = chunk.Text,
                title = chunk.Source.Title,
                url = chunk.Source.Url,
                path = chunk.Source.Path,
                language = chunk.Source.Language,
                type = chunk.Source.Type,
                sourceId = chunk.Source.Id,
                chunkIndex = chunk.Index
            }
        });

        var response = await httpClient.PutAsJsonAsync($"/collections/{_collection}/points?wait=true", new { points }, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public async Task<IReadOnlyList<RetrievedChunk>> SearchAsync(float[] vector, int limit, CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.PostAsJsonAsync($"/collections/{_collection}/points/search", new
        {
            vector,
            limit,
            with_payload = true
        }, cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            throw new VectorCollectionNotFoundException(_collection, StoreUrl);
        }

        await EnsureSuccessAsync(response, "search", cancellationToken);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        var results = json.RootElement.GetProperty("result");

        return results.EnumerateArray().Select(point =>
        {
            var payload = point.GetProperty("payload");

            var source = new SourceRef(Read(payload, "sourceId") ?? "", Read(payload, "title") ?? "Source",
                                       Read(payload, "url"), Read(payload, "path"), Read(payload, "language"), Read(payload, "type") ?? "document");

            var chunk = new DocumentChunk(point.GetProperty("id").ToString(), Read(payload, "text") ?? "", source,
                                          payload.TryGetProperty("chunkIndex", out var index) ? index.GetInt32() : 0);

            return new RetrievedChunk(chunk, point.GetProperty("score").GetSingle());
        }).ToArray();
    }

    public async Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        using var response = await httpClient.GetAsync($"/collections/{_collection}", cancellationToken);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await EnsureSuccessAsync(response, "collection lookup", cancellationToken);

        return true;
    }

    /// <summary>
    /// Like <see cref="HttpResponseMessage.EnsureSuccessStatusCode"/>, but includes Qdrant's error body
    /// (e.g. a vector dimension mismatch) in the exception message.
    /// </summary>
    private async Task EnsureSuccessAsync(HttpResponseMessage response, string operation, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(cancellationToken);

        if (body.Length > MaxErrorBodyLength)
        {
            body = $"{body[..MaxErrorBodyLength]}...";
        }

        throw new HttpRequestException(
            $"Qdrant {operation} in collection '{_collection}' failed with {(int)response.StatusCode} ({response.ReasonPhrase}): {body}",
            inner: null,
            response.StatusCode);
    }

    private static string? Read(JsonElement element, string property) => element.TryGetProperty(property, out var value) && (value.ValueKind != JsonValueKind.Null) ? value.GetString() : null;
}

internal static class GuidUtility
{
    public static Guid Create(string value)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes(value));

        return new Guid(bytes);
    }
}

public interface IConfigurationAccessor
{
    string Collection { get; }
}
