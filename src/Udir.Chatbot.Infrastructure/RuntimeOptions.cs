using System.Globalization;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OllamaSharp.Models;

namespace Udir.Chatbot.Infrastructure;

/// <summary>Timeouts, retrieval size, and Ollama inference settings. Defaults apply when a setting is omitted.</summary>
public sealed record RuntimeOptions(
    int OllamaTimeoutSeconds = 300,
    int QdrantTimeoutSeconds = 30,
    int TopK = 3,
    string KeepAlive = "-1m",
    int NumCtx = 4096,
    int NumPredict = 512,
    bool WarmUpOnStartup = true)
{
    /// <summary>Chat options for Ollama: <c>options.num_ctx</c>, <c>options.num_predict</c> and top-level <c>keep_alive</c>.</summary>
    public ChatOptions ToChatOptions() =>
        new ChatOptions { AdditionalProperties = KeepAliveProperties() }
            .AddOllamaOption(OllamaOption.NumCtx, NumCtx)
            .AddOllamaOption(OllamaOption.NumPredict, NumPredict);

    /// <summary>Embedding options for Ollama: top-level <c>keep_alive</c>.</summary>
    public EmbeddingGenerationOptions ToEmbeddingOptions() =>
        new() { AdditionalProperties = KeepAliveProperties() };

    /// <summary>
    /// Always sends a string: integers become seconds durations ("-1" -> "-1s", since Ollama rejects unitless values);
    /// anything else is sent trimmed as-is, e.g. "24h" or "-1m".
    /// </summary>
    private AdditionalPropertiesDictionary KeepAliveProperties()
    {
        var properties = new AdditionalPropertiesDictionary();
        if (string.IsNullOrWhiteSpace(KeepAlive))
            return properties;

        var value = KeepAlive.Trim();
        properties["keep_alive"] = long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds)
            ? $"{seconds.ToString(CultureInfo.InvariantCulture)}s"
            : value;
        return properties;
    }
}
