using OllamaSharp;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class OllamaModelCatalogTests
{
    [Theory]
    [InlineData("bge-m3", "bge-m3:latest", true)]
    [InlineData("bge-m3", "bge-m3", true)]
    [InlineData("bge-m3:latest", "bge-m3:latest", true)]
    [InlineData("BGE-M3", "bge-m3:latest", true)]
    [InlineData("  bge-m3  ", "bge-m3:latest", true)]
    [InlineData("bge-m3:567m", "bge-m3:567m", true)]
    [InlineData("bge-m3:567m", "bge-m3:latest", false)]
    [InlineData("bge-m3", "bge-m3:567m", false)]
    [InlineData("bge-m3", "nomic-embed-text:latest", false)]
    [InlineData("myorg/bge-m3", "myorg/bge-m3:latest", true)]
    [InlineData("myorg/bge-m3", "bge-m3:latest", false)]
    [InlineData("localhost:5000/bge-m3", "localhost:5000/bge-m3:latest", true)]
    [InlineData("localhost:5000/bge-m3:567m", "localhost:5000/bge-m3:567m", true)]
    [InlineData("localhost:5000/bge-m3:567m", "localhost:5000/bge-m3:latest", false)]
    [InlineData("", "bge-m3:latest", false)]
    [InlineData("", "", false)]
    public void IsModelMatch_WithRequestedAndInstalledNames_ReturnsExpected(
        string requested,
        string installed,
        bool expected
    )
    {
        Assert.Equal(expected, OllamaModelCatalog.IsModelMatch(requested, installed));
    }

    [Fact]
    public async Task ListModelNamesAsync_ModelsInstalled_ReturnsNonBlankNamesAndModelFields()
    {
        var client = new OllamaApiClient(StubHttpHandler.Client(
            _ => StubHttpHandler.Json("""{"models":[{"name":"bge-m3:latest","model":"bge-m3:latest"},{"name":"","model":"llama3.1:8b"}]}"""),
            TestEndpoints.OllamaUrl));

        var names = await OllamaModelCatalog.ListModelNamesAsync(client);

        Assert.Equal(["bge-m3:latest", "bge-m3:latest", "llama3.1:8b"], names);
    }

    [Fact]
    public void ContainsModel_UntaggedRequestAndLatestInstalled_ReturnsTrue()
    {
        Assert.True(OllamaModelCatalog.ContainsModel(["llama3.1:8b", "bge-m3:latest"], "bge-m3"));
    }

    [Fact]
    public void ContainsModel_ModelNotInstalled_ReturnsFalse()
    {
        Assert.False(OllamaModelCatalog.ContainsModel(["bge-m3:latest"], "llama3.1:8b"));
    }
}
