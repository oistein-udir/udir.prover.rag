using OllamaSharp;

namespace Udir.Chatbot.Infrastructure;

/// <summary>
/// Lists the models installed in Ollama and matches requested model names against them.
/// Shared by the ingestion tool's startup guard and the API's readiness check.
/// </summary>
public static class OllamaModelCatalog
{
    private const string DefaultTag = "latest";

    /// <summary>
    /// Returns the names of the locally installed models, including both the <c>name</c> and
    /// <c>model</c> fields reported by Ollama. Exceptions from the client propagate unchanged.
    /// </summary>
    public static async Task<string[]> ListModelNamesAsync(
        IOllamaApiClient client,
        CancellationToken cancellationToken = default
    )
    {
        var localModels = await client.ListLocalModelsAsync(cancellationToken);

        return localModels
            .SelectMany(localModel => new[] { localModel.Name, localModel.ModelName })
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToArray();
    }

    /// <summary>
    /// Returns <c>true</c> when any of <paramref name="installed"/> satisfies <paramref name="requested"/>
    /// according to <see cref="IsModelMatch"/>.
    /// </summary>
    public static bool ContainsModel(IEnumerable<string> installed, string requested) =>
        installed.Any(name => IsModelMatch(requested, name));

    /// <summary>
    /// Determines whether a locally installed model name satisfies the requested model name.
    /// A requested name without a tag matches the <c>latest</c> tag; a requested name with a
    /// tag must match exactly. Comparison is case-insensitive and ignores surrounding whitespace.
    /// Blank names never match.
    /// </summary>
    public static bool IsModelMatch(string requested, string installed) =>
        !string.IsNullOrWhiteSpace(requested)
        && !string.IsNullOrWhiteSpace(installed)
        && string.Equals(
            NormalizeModelName(requested),
            NormalizeModelName(installed),
            StringComparison.OrdinalIgnoreCase
        );

    private static string NormalizeModelName(string name)
    {
        var trimmed = name.Trim();
        var lastSlash = trimmed.LastIndexOf('/');

        // Only a colon after the last '/' is a tag separator; earlier colons belong to a registry host:port.
        return trimmed.IndexOf(':', lastSlash + 1) >= 0 ? trimmed : $"{trimmed}:{DefaultTag}";
    }
}
