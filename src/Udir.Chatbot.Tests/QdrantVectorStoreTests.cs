using System.Net;
using Udir.Chatbot.Core;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class QdrantVectorStoreTests
{
    private const string CollectionMissingJson = """{"status":{"error":"Not found: Collection `udir-praver` doesn't exist!"},"time":0.0001}""";

    [Fact]
    public async Task SearchAsync_CollectionMissing_ThrowsVectorCollectionNotFoundException()
    {
        var store = TestEndpoints.VectorStore(_ => StubHttpHandler.Json(CollectionMissingJson, HttpStatusCode.NotFound));

        var exception = await Assert.ThrowsAsync<VectorCollectionNotFoundException>(() => store.SearchAsync([0.1f], limit: 5));

        Assert.Equal(TestEndpoints.Collection, exception.CollectionName);
        Assert.Equal(TestEndpoints.QdrantUrl, exception.StoreUrl);
        Assert.Equal(
            $"Vector collection '{TestEndpoints.Collection}' does not exist in Qdrant at {TestEndpoints.QdrantUrl}. Run the ingestion tool to create and populate it.",
            exception.Message);
    }

    [Fact]
    public async Task SearchAsync_BadRequest_ThrowsHttpRequestExceptionWithResponseBody()
    {
        var store = TestEndpoints.VectorStore(_ => StubHttpHandler.Json(
            """{"status":{"error":"Wrong input: Vector dimension error: expected dim: 1024, got 1"}}""",
            HttpStatusCode.BadRequest));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => store.SearchAsync([0.1f], limit: 5));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Contains("Vector dimension error", exception.Message);
    }

    [Fact]
    public async Task SearchAsync_ErrorBodyLongerThan500Characters_TruncatesBodyWithEllipsis()
    {
        var body = new string('x', 600);
        var store = TestEndpoints.VectorStore(_ => StubHttpHandler.Text(body, HttpStatusCode.InternalServerError));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => store.SearchAsync([0.1f], limit: 5));

        Assert.Equal(
            $"Qdrant search in collection '{TestEndpoints.Collection}' failed with 500 (Internal Server Error): {new string('x', 500)}...",
            exception.Message);
    }

    [Fact]
    public async Task SearchAsync_Success_ReturnsChunksWithSources()
    {
        var store = TestEndpoints.VectorStore(_ => StubHttpHandler.Json(
            """{"result":[{"id":"6f1c0a52-3c3e-4a4f-9a51-1c2f2d1b7e10","score":0.9,"payload":{"text":"NP starter i uke 36.","title":"Nasjonale prøver","url":"https://www.udir.no/np","sourceId":"np","chunkIndex":2}}]}"""));

        var results = await store.SearchAsync([0.1f], limit: 5);

        var result = Assert.Single(results);
        Assert.Equal("NP starter i uke 36.", result.Chunk.Text);
        Assert.Equal("Nasjonale prøver", result.Chunk.Source.Title);
        Assert.Equal(2, result.Chunk.Index);
    }

    [Fact]
    public async Task CollectionExistsAsync_Ok_ReturnsTrue()
    {
        var store = TestEndpoints.VectorStore(_ => StubHttpHandler.Json("""{"result":{"status":"green"}}"""));

        Assert.True(await store.CollectionExistsAsync());
    }

    [Fact]
    public async Task CollectionExistsAsync_NotFound_ReturnsFalse()
    {
        var store = TestEndpoints.VectorStore(_ => StubHttpHandler.Json(CollectionMissingJson, HttpStatusCode.NotFound));

        Assert.False(await store.CollectionExistsAsync());
    }

    [Fact]
    public async Task CollectionExistsAsync_ServerError_ThrowsHttpRequestException()
    {
        var store = TestEndpoints.VectorStore(_ => StubHttpHandler.Json("""{"status":{"error":"boom"}}""", HttpStatusCode.InternalServerError));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(() => store.CollectionExistsAsync());

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Contains("boom", exception.Message);
    }
}
