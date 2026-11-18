using OllamaSharp;
using OllamaSharp.Models.Exceptions;
using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Ingestion.Helpers;

/// <summary>
///     Verifies at startup that Ollama is reachable and that the embedding model is available,
///     optionally pulling it when missing.
/// </summary>
internal static class OllamaModelGuard
{
    private static readonly TimeSpan ReachabilityTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    ///     Returns <c>true</c> when Ollama is reachable at <paramref name="ollamaUrl" /> and
    ///     <paramref name="embeddingModel" /> is available (after pulling it, if
    ///     <paramref name="pullMissing" /> is set). Writes a diagnostic to standard error and returns
    ///     <c>false</c> otherwise.
    /// </summary>
    /// <exception cref="OperationCanceledException">
    ///     <paramref name="cancellationToken" /> was cancelled.
    /// </exception>
    public static Task<bool> EnsureEmbeddingModelAvailableAsync(string ollamaUrl,
                                                                string embeddingModel,
                                                                bool pullMissing,
                                                                CancellationToken cancellationToken = default) => EnsureEmbeddingModelAvailableAsync(ollamaUrl,
                                                                                                                                                     embeddingModel,
                                                                                                                                                     pullMissing,
                                                                                                                                                     new HttpClientHandler(),
                                                                                                                                                     Console.Out,
                                                                                                                                                     Console.Error,
                                                                                                                                                     cancellationToken);

    /// <summary>
    ///     Test seam for <see cref="EnsureEmbeddingModelAvailableAsync(string, string, bool, CancellationToken)" />
    ///     that sends requests through <paramref name="handler" /> (which it disposes) and writes progress to
    ///     <paramref name="output" /> and diagnostics to <paramref name="error" />.
    /// </summary>
    internal static async Task<bool> EnsureEmbeddingModelAvailableAsync(string ollamaUrl,
                                                                        string embeddingModel,
                                                                        bool pullMissing,
                                                                        HttpMessageHandler handler,
                                                                        TextWriter output,
                                                                        TextWriter error,
                                                                        CancellationToken cancellationToken)
    {
        // Infinite HttpClient timeout so a multi-GB pull is not aborted after 100 s;
        // the reachability probe gets its own short timeout.
        using var httpClient = new HttpClient(handler, disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };

        if (!TryCreateBaseAddress(ollamaUrl, out var baseAddress))
        {
            error.WriteLine($"Invalid Ollama URL '{ollamaUrl}'. Pass an absolute http(s) URL with --ollama, e.g. --ollama http://localhost:11434.");

            return false;
        }

        httpClient.BaseAddress = baseAddress;
        using var client = new OllamaApiClient(httpClient);

        var localModels = await TryListModelsAsync(client, ollamaUrl, error, cancellationToken);

        if (localModels is null)
        {
            return false;
        }

        if (OllamaModelCatalog.ContainsModel(localModels, embeddingModel))
        {
            return true;
        }

        if (!pullMissing)
        {
            error.WriteLine($"Embedding model '{embeddingModel}' not found at {ollamaUrl}. Run `docker compose exec ollama ollama pull {embeddingModel}` (or `ollama pull {embeddingModel}` for a host install), or re-run with --pull-missing.");

            return false;
        }

        if (!await TryPullAsync(client, ollamaUrl, embeddingModel, output, error, cancellationToken))
        {
            return false;
        }

        var modelsAfterPull = await TryListModelsAsync(client, ollamaUrl, error, cancellationToken);

        if (modelsAfterPull is null)
        {
            return false;
        }

        if (!OllamaModelCatalog.ContainsModel(modelsAfterPull, embeddingModel))
        {
            error.WriteLine($"Pull of embedding model '{embeddingModel}' finished, but Ollama at {ollamaUrl} does not list it. Check the model name and the Ollama logs.");

            return false;
        }

        output.WriteLine($"Pulled embedding model '{embeddingModel}'.");

        return true;
    }

    private static bool TryCreateBaseAddress(string ollamaUrl, out Uri baseAddress) => Uri.TryCreate(ollamaUrl, UriKind.Absolute, out baseAddress!)
                                                                                       && ((baseAddress.Scheme == Uri.UriSchemeHttp) || (baseAddress.Scheme == Uri.UriSchemeHttps));

    /// <summary>
    ///     Lists the names of the locally installed models, or writes a diagnostic to
    ///     <paramref name="error" /> and returns <c>null</c> when Ollama cannot be reached.
    /// </summary>
    private static async Task<string[]?> TryListModelsAsync(OllamaApiClient client,
                                                            string ollamaUrl,
                                                            TextWriter error,
                                                            CancellationToken cancellationToken)
    {
        using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probeCts.CancelAfter(ReachabilityTimeout);

        try
        {
            return await OllamaModelCatalog.ListModelNamesAsync(client, probeCts.Token);
        }
        catch (Exception ex) when (
            ex is HttpRequestException or IOException or OllamaException
            || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        )
        {
            error.WriteLine($"Could not reach Ollama at {ollamaUrl}. Make sure Ollama is running (e.g. `docker compose up -d ollama`) and that --ollama points to it. ({ex.Message})");

            return null;
        }
    }

    private static async Task<bool> TryPullAsync(OllamaApiClient client,
                                                 string ollamaUrl,
                                                 string embeddingModel,
                                                 TextWriter output,
                                                 TextWriter error,
                                                 CancellationToken cancellationToken)
    {
        output.WriteLine($"Embedding model '{embeddingModel}' not found at {ollamaUrl}. Pulling it now...");

        string? lastLine = null;

        try
        {
            await foreach (var progress in client.PullModelAsync(embeddingModel, cancellationToken))
            {
                if (progress is null)
                {
                    continue;
                }

                var line = progress.Total > 0
                    ? $"  {progress.Status} {progress.Percent:F0}%"
                    : $"  {progress.Status}";

                // Ollama streams many identical updates; only print when the visible text changes.
                if (line != lastLine)
                {
                    output.WriteLine(line);
                    lastLine = line;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OllamaException)
        {
            error.WriteLine($"Failed to pull embedding model '{embeddingModel}' from {ollamaUrl}: {ex.Message}");

            return false;
        }

        // OllamaSharp ends the progress stream silently on cancellation instead of throwing.
        cancellationToken.ThrowIfCancellationRequested();

        return true;
    }
}
