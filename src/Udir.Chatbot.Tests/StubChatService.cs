using Udir.Chatbot.Core;

namespace Udir.Chatbot.Tests;

/// <summary>An <see cref="IChatService"/> whose answer is produced by <see cref="Stream"/>.</summary>
internal sealed class StubChatService : IChatService
{
    public Func<CancellationToken, IAsyncEnumerable<string>> Stream { get; set; } = _ => Tokens("Hei");

    public IReadOnlyList<SourceRef> LastSources { get; set; } = [];

    public IAsyncEnumerable<string> StreamAsync(ChatRequest request, CancellationToken cancellationToken = default) =>
        Stream(cancellationToken);

    /// <summary>Yields <paramref name="tokens"/>.</summary>
    public static async IAsyncEnumerable<string> Tokens(params string[] tokens)
    {
        foreach (var token in tokens)
        {
            await Task.Yield();
            yield return token;
        }
    }

    /// <summary>Yields <paramref name="tokens"/>, then throws <paramref name="failure"/>.</summary>
    public static async IAsyncEnumerable<string> TokensThenThrow(Exception failure, params string[] tokens)
    {
        foreach (var token in tokens)
        {
            await Task.Yield();
            yield return token;
        }

        throw failure;
    }
}
