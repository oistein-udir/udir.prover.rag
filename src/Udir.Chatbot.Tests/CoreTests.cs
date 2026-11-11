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
    public void PiiScrubberMasksNorwegianIdentifiersEmailAndPhone()
    {
        var result = new PiiScrubber().Scrub("12345678901 ola@example.no +47 123 45 678");
        Assert.DoesNotContain("12345678901", result);
        Assert.DoesNotContain("ola@example.no", result);
        Assert.Contains("[PHONE]", result);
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

    [Fact]
    public void AuthDisabledIsRejectedOutsideDevelopment()
    {
        var exception = Assert.Throws<InvalidOperationException>(() => AuthConfigurationGuard.Validate(true, "Production"));
        Assert.Contains("Development", exception.Message);
    }
}
