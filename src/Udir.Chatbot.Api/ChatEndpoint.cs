using System.Text.Json;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Api;

/// <summary>
/// Handles <c>POST /api/chat</c>: streams the answer as server-sent events.
/// </summary>
/// <remarks>
/// <para>
/// A blank message is rejected with a 400 ProblemDetails response (<c>detail</c>: "Message is
/// required."). A recognised upstream failure before the first token (retrieval or the first model
/// call) becomes a 502/503 ProblemDetails response with a stable <c>code</c> extension (see
/// <see cref="UpstreamFailureCodes"/>); any other failure at that point is left to the exception
/// handler (500 ProblemDetails).
/// </para>
/// <para>
/// Once streaming has started the response is <c>200 text/event-stream</c> with these events:
/// <list type="bullet">
/// <item><c>token</c>: a JSON string with the next piece of the answer; zero or more.</item>
/// <item><c>sources</c>: a JSON array of the sources used (camelCase <see cref="SourceRef"/>); sent last
/// when the answer completes.</item>
/// <item><c>error</c>: sent instead of <c>sources</c>, as the final event, when the answer fails after
/// streaming has started. Its data is a camelCase JSON object
/// <c>{ "status": 503, "code": "ollama_unreachable", "title": "...", "detail": "..." }</c>, where
/// <c>status</c> is the HTTP status the failure would have had and <c>code</c> is one of
/// <see cref="UpstreamFailureCodes"/> (<c>internal_error</c> for unrecognised failures).</item>
/// </list>
/// </para>
/// <para>
/// In both ProblemDetails responses and <c>error</c> events, <c>detail</c> is the operator diagnostic
/// only when <see cref="ErrorDiagnosticsOptions.IncludeDiagnostics"/> is set; otherwise it is a generic
/// message without internal names. The full diagnostic is always logged. If writing to the client
/// fails (e.g. it disconnected), streaming stops without writing anything else.
/// </para>
/// </remarks>
internal static class ChatEndpoint
{
    public static async Task<IResult> HandleAsync(
        ChatRequest request,
        IChatService chat,
        UpstreamEndpoints endpoints,
        ErrorDiagnosticsOptions diagnostics,
        ILoggerFactory loggerFactory,
        HttpContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
            return Results.Problem(statusCode: StatusCodes.Status400BadRequest, title: "Invalid request", detail: "Message is required.");

        var logger = loggerFactory.CreateLogger(typeof(ChatEndpoint).FullName!);
        var cancellationToken = context.RequestAborted;

        try
        {
            await using var tokens = chat.StreamAsync(request, cancellationToken).GetAsyncEnumerator(cancellationToken);
            bool hasToken;

            try
            {
                // Retrieval and the first model call run inside the first MoveNextAsync, before anything is
                // written, so their failures can still be returned as a proper HTTP error.
                hasToken = await tokens.MoveNextAsync();
            }
            catch (Exception ex) when (UpstreamErrorClassifier.Classify(ex, endpoints) is { } failure)
            {
                logger.LogWarning(ex, "Chat request failed before streaming ({Code}): {Detail}", failure.Code, failure.Detail);

                return ToProblem(failure, diagnostics);
            }

            context.Response.Headers.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache";

            while (hasToken)
            {
                // Write failures are not caught here: the client is gone, so nothing more can be sent.
                await WriteEventAsync(context, "token", JsonSerializer.Serialize(tokens.Current), cancellationToken);

                try
                {
                    hasToken = await tokens.MoveNextAsync();
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // Headers are already sent, so the status code can no longer change; report the failure in-stream.
                    var failure = UpstreamErrorClassifier.Classify(ex, endpoints) ?? UpstreamErrorClassifier.Unexpected;
                    logger.LogError(ex, "Chat stream failed after streaming started ({Code}): {Detail}", failure.Code, failure.Detail);
                    await WriteEventAsync(context, "error", JsonSerializer.Serialize(ToStreamError(failure, diagnostics), JsonSerializerOptions.Web), cancellationToken);

                    return Results.Empty;
                }
            }

            await WriteEventAsync(context, "sources", JsonSerializer.Serialize(chat.LastSources, JsonSerializerOptions.Web), cancellationToken);
        }
        catch (Exception ex) when (cancellationToken.IsCancellationRequested && ex is OperationCanceledException or IOException)
        {
            logger.LogDebug(ex, "Chat request was aborted by the client.");
        }

        return Results.Empty;
    }

    private static IResult ToProblem(UpstreamFailure failure, ErrorDiagnosticsOptions diagnostics) =>
        Results.Problem(
            detail: diagnostics.IncludeDiagnostics ? failure.Detail : failure.PublicDetail,
            statusCode: failure.Status,
            title: failure.Title,
            extensions: new Dictionary<string, object?> { ["code"] = failure.Code });

    private static StreamError ToStreamError(UpstreamFailure failure, ErrorDiagnosticsOptions diagnostics) =>
        new(failure.Status, failure.Code, failure.Title, diagnostics.IncludeDiagnostics ? failure.Detail : failure.PublicDetail);

    private static async Task WriteEventAsync(HttpContext context, string eventName, string json, CancellationToken cancellationToken)
    {
        await context.Response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", cancellationToken);
        await context.Response.Body.FlushAsync(cancellationToken);
    }

    /// <summary>The data of an <c>error</c> event.</summary>
    private sealed record StreamError(int Status, string Code, string Title, string Detail);
}
