using System.Net;
using OllamaSharp.Models.Exceptions;
using Udir.Chatbot.Core;

namespace Udir.Chatbot.Infrastructure;

/// <summary>The external endpoints and names the chatbot is configured with, used in diagnostics.</summary>
public sealed record UpstreamEndpoints(
    string OllamaUrl,
    string ChatModel,
    string EmbeddingModel,
    string QdrantUrl,
    string Collection
);

/// <summary>
/// A description of a failed request. <paramref name="Code"/> is a stable, machine-readable
/// identifier and <paramref name="Title"/> a short summary; both are safe to show to any client.
/// <paramref name="Detail"/> tells an operator how to fix the failure and may contain internal URLs,
/// model and collection names, commands and upstream error messages, so it must only be logged or
/// shown when diagnostics are enabled. <paramref name="PublicDetail"/> is a generic explanation
/// without internal names, for everyone else.
/// </summary>
public sealed record UpstreamFailure(int Status, string Code, string Title, string Detail, string PublicDetail);

/// <summary>Stable values of <see cref="UpstreamFailure.Code"/>.</summary>
public static class UpstreamFailureCodes
{
    public const string VectorCollectionMissing = "vector_collection_missing";
    public const string OllamaModelMissing = "ollama_model_missing";
    public const string OllamaUnreachable = "ollama_unreachable";
    public const string OllamaError = "ollama_error";
    public const string QdrantUnreachable = "qdrant_unreachable";
    public const string QdrantError = "qdrant_error";
    public const string UpstreamTimeout = "upstream_timeout";
    public const string InternalError = "internal_error";
}

/// <summary>Maps exceptions raised by the chat pipeline to client-facing failures.</summary>
public static class UpstreamErrorClassifier
{
    private const string TemporarilyUnavailable = "The service is temporarily unavailable. Please try again later.";
    private const string DependencyError = "A service the chatbot depends on returned an error. Please try again later.";

    /// <summary>The failure reported when an exception is not recognised as an upstream failure.</summary>
    public static readonly UpstreamFailure Unexpected = new(
        (int)HttpStatusCode.InternalServerError,
        UpstreamFailureCodes.InternalError,
        "Unexpected error",
        "The request failed because of an unexpected error. Please try again.",
        "The request failed because of an unexpected error. Please try again."
    );

    /// <summary>
    /// Returns the failure describing <paramref name="exception"/>, or <c>null</c> when it is not a
    /// recognised upstream failure (callers should then treat it as an unexpected server error).
    /// </summary>
    /// <remarks>
    /// An Ollama failure is reported as <see cref="UpstreamFailureCodes.OllamaModelMissing"/> only when
    /// its message says that a model was not found (Ollama answers a request for a model that is not
    /// pulled with 404 and <c>model "x" not found, try pulling it first</c>, which
    /// <see cref="OllamaErrorDetailsHandler"/> puts into the exception message). Any other 404 means the
    /// URL does not point to the Ollama API and is reported as <see cref="UpstreamFailureCodes.OllamaError"/>.
    /// </remarks>
    public static UpstreamFailure? Classify(Exception exception, UpstreamEndpoints endpoints) =>
        exception switch
        {
            VectorCollectionNotFoundException missing => new UpstreamFailure(
                (int)HttpStatusCode.ServiceUnavailable,
                UpstreamFailureCodes.VectorCollectionMissing,
                "Knowledge base not available",
                $"Vector collection '{missing.CollectionName}' was not found in Qdrant at {endpoints.QdrantUrl}. Run the ingestion tool to create and populate it.",
                "The knowledge base has not been set up yet. Please try again later."
            ),
            UpstreamDependencyException { Dependency: UpstreamDependency.Qdrant } wrapped => ClassifyQdrant(
                wrapped.InnerException!,
                endpoints
            ),
            UpstreamDependencyException { Dependency: var dependency } wrapped => ClassifyOllama(
                wrapped.InnerException!,
                dependency == UpstreamDependency.OllamaChat ? endpoints.ChatModel : endpoints.EmbeddingModel,
                endpoints
            ),
            _ => null,
        };

    /// <summary>
    /// Returns whether a failure from an upstream call should be wrapped in an
    /// <see cref="UpstreamDependencyException"/>: everything except already-classified
    /// exceptions and cancellation requested by <paramref name="cancellationToken"/>.
    /// </summary>
    internal static bool ShouldWrap(Exception exception, CancellationToken cancellationToken) =>
        exception is not (UpstreamDependencyException or VectorCollectionNotFoundException)
        && !(exception is OperationCanceledException && cancellationToken.IsCancellationRequested);

    private static UpstreamFailure ClassifyOllama(Exception inner, string model, UpstreamEndpoints endpoints) =>
        inner switch
        {
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } or OllamaException when IsModelNotFound(inner.Message) =>
                ModelMissing(model, endpoints),
            HttpRequestException { StatusCode: HttpStatusCode.NotFound } => new UpstreamFailure(
                (int)HttpStatusCode.BadGateway,
                UpstreamFailureCodes.OllamaError,
                "AI service error",
                $"Ollama at {endpoints.OllamaUrl} returned 404 Not Found for model '{model}'. Check that Ollama:BaseUrl points to the Ollama API. ({inner.Message})",
                DependencyError
            ),
            _ when IsTimeout(inner) => Timeout("Ollama", endpoints.OllamaUrl),
            _ when IsConnectionFailure(inner) => new UpstreamFailure(
                (int)HttpStatusCode.ServiceUnavailable,
                UpstreamFailureCodes.OllamaUnreachable,
                "AI service unavailable",
                $"Could not reach Ollama at {endpoints.OllamaUrl}. Make sure Ollama is running (e.g. `docker compose up -d ollama`).",
                TemporarilyUnavailable
            ),
            _ => new UpstreamFailure(
                (int)HttpStatusCode.BadGateway,
                UpstreamFailureCodes.OllamaError,
                "AI service error",
                $"Ollama at {endpoints.OllamaUrl} returned an error for model '{model}': {inner.Message}",
                DependencyError
            ),
        };

    private static UpstreamFailure ClassifyQdrant(Exception inner, UpstreamEndpoints endpoints)
    {
        if (IsTimeout(inner))
        {
            return Timeout("Qdrant", endpoints.QdrantUrl);
        }

        if (IsConnectionFailure(inner))
        {
            return new UpstreamFailure(
                (int)HttpStatusCode.ServiceUnavailable,
                UpstreamFailureCodes.QdrantUnreachable,
                "Knowledge base unavailable",
                $"Could not reach Qdrant at {endpoints.QdrantUrl}. Make sure Qdrant is running (e.g. `docker compose up -d qdrant`).",
                TemporarilyUnavailable
            );
        }

        return new UpstreamFailure(
            (int)HttpStatusCode.BadGateway,
            UpstreamFailureCodes.QdrantError,
            "Knowledge base error",
            $"Qdrant at {endpoints.QdrantUrl} returned an error for collection '{endpoints.Collection}': {inner.Message}",
            DependencyError
        );
    }

    private static UpstreamFailure ModelMissing(string model, UpstreamEndpoints endpoints) =>
        new(
            (int)HttpStatusCode.ServiceUnavailable,
            UpstreamFailureCodes.OllamaModelMissing,
            "AI model not available",
            $"Ollama model '{model}' is not available at {endpoints.OllamaUrl}. Pull it with `docker compose exec ollama ollama pull {model}` (or `ollama pull {model}` for a host install).",
            "The AI model is not available right now. Please try again later."
        );

    private static UpstreamFailure Timeout(string service, string url) =>
        new(
            (int)HttpStatusCode.ServiceUnavailable,
            UpstreamFailureCodes.UpstreamTimeout,
            "Upstream service timed out",
            $"{service} at {url} did not respond in time. Try again shortly.",
            TemporarilyUnavailable
        );

    // Ollama: `model "llama3.1:8b" not found, try pulling it first`.
    private static bool IsModelNotFound(string message) =>
        message.Contains("model", StringComparison.OrdinalIgnoreCase)
        && message.Contains("not found", StringComparison.OrdinalIgnoreCase);

    // HttpClient reports its own timeout as TaskCanceledException (with a TimeoutException inside).
    private static bool IsTimeout(Exception exception) =>
        exception is TimeoutException or OperationCanceledException;

    // No status code means the request never got an HTTP response (refused, DNS failure, dropped connection).
    private static bool IsConnectionFailure(Exception exception) =>
        exception is HttpRequestException { StatusCode: null } or IOException;
}
