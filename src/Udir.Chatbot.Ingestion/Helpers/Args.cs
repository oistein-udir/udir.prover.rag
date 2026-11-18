namespace Udir.Chatbot.Ingestion.Helpers;

/// <summary>
///     Parses command-line arguments of the form <c>--key value</c>. A token is a key only when it
///     starts with <see cref="KeyPrefix" /> and has a name after it; a key followed by another key, or by
///     nothing, is a boolean flag with the value <c>"true"</c>. Any other token after a key is that key's
///     value (so <c>--offset -1</c> yields <c>"-1"</c>), and tokens that follow no key are ignored.
///     Keys are case-insensitive, and when a key is repeated the last value wins.
/// </summary>
internal static class Args
{
    public const string KeyPrefix = "--";

    private const string FlagValue = "true";

    private static readonly HashSet<string> FalseValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "false",
        "no",
        "off",
        "0"
    };

    public static Dictionary<string, string> Parse(string[] values)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < values.Length; index++)
        {
            var token = values[index];

            if (!IsKey(token))
            {
                continue;
            }

            var hasValue = (index + 1 < values.Length) && !IsKey(values[index + 1]);

            result[token[KeyPrefix.Length..]] = hasValue ? values[++index] : FlagValue;
        }

        return result;
    }

    /// <summary>
    ///     Returns <c>true</c> when <paramref name="key" /> is present, unless its value is <c>false</c>,
    ///     <c>no</c>, <c>off</c> or <c>0</c> (case-insensitive). Any other value, including an
    ///     unrecognised one, enables the flag, because supplying the key signals intent.
    /// </summary>
    public static bool IsFlagSet(this IReadOnlyDictionary<string, string> args, string key) => args.TryGetValue(key, out var value) && !FalseValues.Contains(value.Trim());

    private static bool IsKey(string token) => (token.Length > KeyPrefix.Length) && token.StartsWith(KeyPrefix, StringComparison.Ordinal);
}
