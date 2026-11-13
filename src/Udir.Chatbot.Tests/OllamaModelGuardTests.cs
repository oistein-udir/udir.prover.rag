using System.Net;
using Udir.Chatbot.Ingestion.Helpers;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class OllamaModelGuardTests
{
    private const string OllamaUrl = "http://ollama.test:11434";
    private const string TagsPath = "/api/tags";
    private const string PullPath = "/api/pull";
    private const string NoModelsJson = """{"models":[]}""";
    private const string BgeM3ModelsJson = """{"models":[{"name":"bge-m3:latest","model":"bge-m3:latest","size":1157672605,"digest":"790764642607"}]}""";

    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    [Theory]
    [InlineData("not a url")]
    [InlineData("localhost:11434")]
    [InlineData("")]
    public async Task EnsureEmbeddingModelAvailableAsync_MalformedUrl_ReturnsFalse(string ollamaUrl)
    {
        var handler = new StubHttpHandler(_ => throw new InvalidOperationException("No request expected."));

        Assert.False(await EnsureAsync(handler, pullMissing: false, ollamaUrl: ollamaUrl));
        Assert.Contains("Invalid Ollama URL", _error.ToString());
        Assert.Empty(handler.RequestedPaths);
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_OllamaUnreachable_ReturnsFalse()
    {
        var handler = new StubHttpHandler(_ => throw new HttpRequestException("Connection refused"));

        Assert.False(await EnsureAsync(handler, pullMissing: true));
        Assert.Contains("Could not reach Ollama", _error.ToString());
        Assert.Contains("Connection refused", _error.ToString());
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_ModelPresent_ReturnsTrue()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(BgeM3ModelsJson));

        Assert.True(await EnsureAsync(handler, pullMissing: false));
        Assert.Equal([TagsPath], handler.RequestedPaths);
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_ModelMissingWithoutPull_ReturnsFalse()
    {
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(NoModelsJson));

        Assert.False(await EnsureAsync(handler, pullMissing: false));
        Assert.Contains("--pull-missing", _error.ToString());
        Assert.DoesNotContain(PullPath, handler.RequestedPaths);
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_ModelMissingAndPullSucceeds_ReturnsTrue()
    {
        var hasPulled = false;
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == PullPath)
            {
                hasPulled = true;
                return StubHttpHandler.NdJson("""{"status":"pulling manifest"}""", """{"status":"pulling 1234","digest":"sha256:1234","total":100,"completed":50}""", """{"status":"success"}""");
            }

            return StubHttpHandler.Json(hasPulled ? BgeM3ModelsJson : NoModelsJson);
        });

        Assert.True(await EnsureAsync(handler, pullMissing: true));
        Assert.Equal([TagsPath, PullPath, TagsPath], handler.RequestedPaths);
        Assert.Contains("pulling 1234 50%", _output.ToString());
        Assert.Contains("Pulled embedding model 'bge-m3'", _output.ToString());
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_PullStreamsError_ReturnsFalse()
    {
        var handler = new StubHttpHandler(request =>
            request.RequestUri!.AbsolutePath == PullPath
                ? StubHttpHandler.NdJson("""{"status":"pulling manifest"}""", """{"error":"pull model manifest: file does not exist"}""")
                : StubHttpHandler.Json(NoModelsJson)
        );

        Assert.False(await EnsureAsync(handler, pullMissing: true));
        Assert.Contains("Failed to pull embedding model 'bge-m3'", _error.ToString());
        Assert.Contains("file does not exist", _error.ToString());
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_PullReturnsServerError_ReturnsFalse()
    {
        var handler = new StubHttpHandler(request =>
            request.RequestUri!.AbsolutePath == PullPath
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : StubHttpHandler.Json(NoModelsJson)
        );

        Assert.False(await EnsureAsync(handler, pullMissing: true));
        Assert.Contains("Failed to pull embedding model 'bge-m3'", _error.ToString());
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_PullConnectionDropped_ReturnsFalse()
    {
        var handler = new StubHttpHandler(request =>
            request.RequestUri!.AbsolutePath == PullPath
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new FailingStream()) }
                : StubHttpHandler.Json(NoModelsJson)
        );

        Assert.False(await EnsureAsync(handler, pullMissing: true));
        Assert.Contains("Failed to pull embedding model 'bge-m3'", _error.ToString());
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_PullSucceedsButModelNotListed_ReturnsFalse()
    {
        var handler = new StubHttpHandler(request =>
            request.RequestUri!.AbsolutePath == PullPath ? StubHttpHandler.NdJson("""{"status":"success"}""") : StubHttpHandler.Json(NoModelsJson)
        );

        Assert.False(await EnsureAsync(handler, pullMissing: true));
        Assert.Contains("does not list it", _error.ToString());
        Assert.DoesNotContain("Pulled embedding model", _output.ToString());
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_CancelledBeforeProbe_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var handler = new StubHttpHandler(_ => StubHttpHandler.Json(BgeM3ModelsJson));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EnsureAsync(handler, pullMissing: true, cancellationToken: cts.Token)
        );
        Assert.Empty(_error.ToString());
    }

    [Fact]
    public async Task EnsureEmbeddingModelAvailableAsync_CancelledDuringPull_ThrowsOperationCanceledException()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath != PullPath)
            {
                return StubHttpHandler.Json(NoModelsJson);
            }

            cts.Cancel();
            return StubHttpHandler.NdJson("""{"status":"pulling manifest"}""");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EnsureAsync(handler, pullMissing: true, cancellationToken: cts.Token)
        );
        Assert.Empty(_error.ToString());
    }

    private Task<bool> EnsureAsync(
        StubHttpHandler handler,
        bool pullMissing,
        string ollamaUrl = OllamaUrl,
        CancellationToken cancellationToken = default
    ) =>
        OllamaModelGuard.EnsureEmbeddingModelAvailableAsync(
            ollamaUrl,
            "bge-m3",
            pullMissing,
            handler,
            _output,
            _error,
            cancellationToken
        );

    /// <summary>A response body whose connection drops on the first read.</summary>
    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new IOException("The response ended prematurely.");

        public override void Flush() { }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
