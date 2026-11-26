using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;
using Udir.Chatbot.Api;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class CoreTests
{
    [Fact]
    public void ChunkerSplitsLongTextWithOverlap()
    {
        var chunker = new TextChunker(20, 5);
        var chunks = chunker.Chunk("one two three four five six seven eight nine ten");
        Assert.True(chunks.Count > 1);
        Assert.Contains(chunks[0].Split(' ').Last(), chunks[1]);
    }

    [Fact]
    public void PromptRequiresGroundingCitationsAndLanguage()
    {
        var prompt = new PromptBuilder().Build("question", [], "nn");
        Assert.Contains("ONLY", prompt);
        Assert.Contains("Cite sources", prompt);
        Assert.Contains("Nynorsk", prompt);
        Assert.Contains("don't know", prompt);
    }
}
