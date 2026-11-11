namespace Udir.Chatbot.Core;

public sealed class PromptBuilder : IPromptBuilder
{
    public string Build(string question, IReadOnlyList<RetrievedChunk> context, string language)
    {
        var languageName = language switch
        {
            "nn" => "Norwegian Nynorsk",
            "en" => "English",
            _    => "Norwegian Bokmål"
        };

        var passages = string.Join("\n\n", context.Select((item, index) =>
                                                              $"[{index + 1}] {item.Chunk.Text}\nSource: {item.Chunk.Source.Title}"));

        return $"Answer ONLY using the provided context. Cite sources using [1], [2], etc. If the context does not contain the answer, say that you don't know. Reply in the user's language ({languageName}).\n\nContext:\n{passages}\n\nQuestion:\n{question}";
    }
}
