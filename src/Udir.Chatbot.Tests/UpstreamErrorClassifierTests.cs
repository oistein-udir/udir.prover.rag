using System.Net;
using OllamaSharp.Models.Exceptions;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class UpstreamErrorClassifierTests
{
    private const string OllamaModelNotFoundMessage = "Ollama returned 404 (Not Found): model \"x\" not found, try pulling it first";

    [Fact]
    public void Classify_VectorCollectionNotFound_Returns503WithIngestionHint()
    {
        var failure = Classify(new VectorCollectionNotFoundException(TestEndpoints.Collection, TestEndpoints.QdrantUrl));

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, failure.Status);
        Assert.Equal(UpstreamFailureCodes.VectorCollectionMissing, failure.Code);
        Assert.Equal(
            $"Vector collection '{TestEndpoints.Collection}' was not found in Qdrant at {TestEndpoints.QdrantUrl}. Run the ingestion tool to create and populate it.",
            failure.Detail);
    }

    [Theory]
    [InlineData(UpstreamDependency.OllamaEmbedding, TestEndpoints.EmbeddingModel)]
    [InlineData(UpstreamDependency.OllamaChat, TestEndpoints.ChatModel)]
    public void Classify_OllamaNotFoundMentioningModel_Returns503NamingModelWithPullHint(UpstreamDependency dependency, string model)
    {
        var failure = Classify(Wrap(dependency, new HttpRequestException(OllamaModelNotFoundMessage, null, HttpStatusCode.NotFound)));

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, failure.Status);
        Assert.Equal(UpstreamFailureCodes.OllamaModelMissing, failure.Code);
        Assert.Equal(
            $"Ollama model '{model}' is not available at {TestEndpoints.OllamaUrl}. Pull it with `docker compose exec ollama ollama pull {model}` (or `ollama pull {model}` for a host install).",
            failure.Detail);
    }

    [Theory]
    [InlineData("Response status code does not indicate success: 404 (Not Found).")]
    [InlineData("Ollama returned 404 (Not Found): 404 page not found")]
    public void Classify_OllamaNotFoundWithoutModelError_Returns502OllamaErrorWithBaseUrlHint(string message)
    {
        var failure = Classify(Wrap(UpstreamDependency.OllamaChat, new HttpRequestException(message, null, HttpStatusCode.NotFound)));

        Assert.Equal((int)HttpStatusCode.BadGateway, failure.Status);
        Assert.Equal(UpstreamFailureCodes.OllamaError, failure.Code);
        Assert.Equal(
            $"Ollama at {TestEndpoints.OllamaUrl} returned 404 Not Found for model '{TestEndpoints.ChatModel}'. Check that Ollama:BaseUrl points to the Ollama API. ({message})",
            failure.Detail);
    }

    [Fact]
    public void Classify_OllamaResponseErrorModelNotFound_ReturnsModelMissing()
    {
        var failure = Classify(Wrap(UpstreamDependency.OllamaChat, new ResponseError("model \"llama3.1:8b\" not found, try pulling it first")));

        Assert.Equal(UpstreamFailureCodes.OllamaModelMissing, failure.Code);
    }

    [Theory]
    [InlineData("invalid options")]
    [InlineData("invalid model name")]
    [InlineData("image not found")]
    public void Classify_OllamaExceptionWithoutModelNotFound_Returns502OllamaError(string message)
    {
        var failure = Classify(Wrap(UpstreamDependency.OllamaChat, new OllamaException(message)));

        Assert.Equal((int)HttpStatusCode.BadGateway, failure.Status);
        Assert.Equal(UpstreamFailureCodes.OllamaError, failure.Code);
        Assert.Equal(
            $"Ollama at {TestEndpoints.OllamaUrl} returned an error for model '{TestEndpoints.ChatModel}': {message}",
            failure.Detail);
    }

    [Fact]
    public void Classify_OllamaConnectionRefused_Returns503Unreachable()
    {
        var failure = Classify(Wrap(UpstreamDependency.OllamaEmbedding, new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (ollama.test:11434)")));

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, failure.Status);
        Assert.Equal(UpstreamFailureCodes.OllamaUnreachable, failure.Code);
        Assert.Equal(
            $"Could not reach Ollama at {TestEndpoints.OllamaUrl}. Make sure Ollama is running (e.g. `docker compose up -d ollama`).",
            failure.Detail);
    }

    [Theory]
    [InlineData(UpstreamDependency.OllamaChat, UpstreamFailureCodes.OllamaUnreachable)]
    [InlineData(UpstreamDependency.OllamaEmbedding, UpstreamFailureCodes.OllamaUnreachable)]
    [InlineData(UpstreamDependency.Qdrant, UpstreamFailureCodes.QdrantUnreachable)]
    public void Classify_IOException_Returns503Unreachable(UpstreamDependency dependency, string expectedCode)
    {
        var failure = Classify(Wrap(dependency, new IOException("The response ended prematurely.")));

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, failure.Status);
        Assert.Equal(expectedCode, failure.Code);
    }

    [Fact]
    public void Classify_OllamaServerError_Returns502WithMessage()
    {
        var failure = Classify(Wrap(UpstreamDependency.OllamaChat, new HttpRequestException("out of memory", null, HttpStatusCode.InternalServerError)));

        Assert.Equal((int)HttpStatusCode.BadGateway, failure.Status);
        Assert.Equal(UpstreamFailureCodes.OllamaError, failure.Code);
        Assert.Equal(
            $"Ollama at {TestEndpoints.OllamaUrl} returned an error for model '{TestEndpoints.ChatModel}': out of memory",
            failure.Detail);
    }

    [Fact]
    public void Classify_QdrantConnectionRefused_Returns503Unreachable()
    {
        var failure = Classify(Wrap(UpstreamDependency.Qdrant, new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (qdrant.test:6333)")));

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, failure.Status);
        Assert.Equal(UpstreamFailureCodes.QdrantUnreachable, failure.Code);
        Assert.Equal(
            $"Could not reach Qdrant at {TestEndpoints.QdrantUrl}. Make sure Qdrant is running (e.g. `docker compose up -d qdrant`).",
            failure.Detail);
    }

    [Fact]
    public void Classify_QdrantBadRequest_Returns502WithQdrantMessage()
    {
        var failure = Classify(Wrap(UpstreamDependency.Qdrant, new HttpRequestException("Vector dimension error", null, HttpStatusCode.BadRequest)));

        Assert.Equal((int)HttpStatusCode.BadGateway, failure.Status);
        Assert.Equal(UpstreamFailureCodes.QdrantError, failure.Code);
        Assert.Equal(
            $"Qdrant at {TestEndpoints.QdrantUrl} returned an error for collection '{TestEndpoints.Collection}': Vector dimension error",
            failure.Detail);
    }

    [Theory]
    [InlineData(UpstreamDependency.OllamaChat)]
    [InlineData(UpstreamDependency.OllamaEmbedding)]
    [InlineData(UpstreamDependency.Qdrant)]
    public void Classify_HttpClientTimeout_Returns503Timeout(UpstreamDependency dependency)
    {
        var failure = Classify(Wrap(dependency, new TaskCanceledException("timed out", new TimeoutException())));

        Assert.Equal((int)HttpStatusCode.ServiceUnavailable, failure.Status);
        Assert.Equal(UpstreamFailureCodes.UpstreamTimeout, failure.Code);
    }

    [Fact]
    public void Classify_UnrecognisedException_ReturnsNull()
    {
        Assert.Null(UpstreamErrorClassifier.Classify(new InvalidOperationException("bug"), TestEndpoints.Endpoints));
    }

    [Fact]
    public void Classify_UnwrappedOperationCanceledException_ReturnsNull()
    {
        Assert.Null(UpstreamErrorClassifier.Classify(new OperationCanceledException(), TestEndpoints.Endpoints));
    }

    public static TheoryData<Exception> ClassifiedFailures() =>
    [
        new VectorCollectionNotFoundException(TestEndpoints.Collection, TestEndpoints.QdrantUrl),
        Wrap(UpstreamDependency.OllamaChat, new HttpRequestException(OllamaModelNotFoundMessage, null, HttpStatusCode.NotFound)),
        Wrap(UpstreamDependency.OllamaEmbedding, new HttpRequestException("Ollama returned 404 (Not Found): 404 page not found", null, HttpStatusCode.NotFound)),
        Wrap(UpstreamDependency.OllamaChat, new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (ollama.test:11434)")),
        Wrap(UpstreamDependency.OllamaChat, new HttpRequestException("out of memory", null, HttpStatusCode.InternalServerError)),
        Wrap(UpstreamDependency.Qdrant, new HttpRequestException(HttpRequestError.ConnectionError, "Connection refused (qdrant.test:6333)")),
        Wrap(UpstreamDependency.Qdrant, new HttpRequestException("Vector dimension error", null, HttpStatusCode.BadRequest)),
        Wrap(UpstreamDependency.Qdrant, new TaskCanceledException("timed out", new TimeoutException())),
    ];

    [Theory]
    [MemberData(nameof(ClassifiedFailures))]
    public void Classify_AnyFailure_DetailIsOperatorDiagnostic(Exception exception)
    {
        var failure = Classify(exception);

        Assert.False(string.IsNullOrWhiteSpace(failure.Detail));
    }

    [Fact]
    public void Unexpected_DetailIsFullExceptionString()
    {
        var exception = new InvalidOperationException("bug");

        var failure = UpstreamErrorClassifier.Unexpected(exception);

        Assert.Equal((int)HttpStatusCode.InternalServerError, failure.Status);
        Assert.Equal(UpstreamFailureCodes.InternalError, failure.Code);
        Assert.Equal(exception.ToString(), failure.Detail);
    }

    private static UpstreamDependencyException Wrap(UpstreamDependency dependency, Exception inner) => new(dependency, inner);

    private static UpstreamFailure Classify(Exception exception)
    {
        var failure = UpstreamErrorClassifier.Classify(exception, TestEndpoints.Endpoints);
        Assert.NotNull(failure);

        return failure;
    }
}
