using Udir.Chatbot.Ingestion.Helpers;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class ArgsTests
{
    [Fact]
    public void Parse_KeyValuePairs_ReturnsValuesByKey()
    {
        var args = Args.Parse(["--ollama", "http://ollama:11434", "--embedding-model", "bge-m3"]);

        Assert.Equal("http://ollama:11434", args["ollama"]);
        Assert.Equal("bge-m3", args["embedding-model"]);
    }

    [Fact]
    public void Parse_FlagFollowedByKey_DoesNotSwallowKey()
    {
        var args = Args.Parse(["--pull-missing", "--path", "./docs"]);

        Assert.Equal("true", args["pull-missing"]);
        Assert.Equal("./docs", args["path"]);
    }

    [Fact]
    public void Parse_FlagAtEnd_IsTrue()
    {
        var args = Args.Parse(["--path", "./docs", "--pull-missing"]);

        Assert.Equal("true", args["pull-missing"]);
    }

    [Fact]
    public void Parse_EmptyArray_ReturnsEmpty()
    {
        Assert.Empty(Args.Parse([]));
    }

    [Fact]
    public void Parse_StrayPositionalValue_IsIgnored()
    {
        var args = Args.Parse(["stray", "--path", "./docs", "./extra"]);

        var pair = Assert.Single(args);
        Assert.Equal("path", pair.Key);
        Assert.Equal("./docs", pair.Value);
    }

    [Fact]
    public void Parse_SingleDashToken_IsNotAKey()
    {
        var args = Args.Parse(["-v", "--path", "./docs"]);

        var pair = Assert.Single(args);
        Assert.Equal("path", pair.Key);
        Assert.Equal("./docs", pair.Value);
    }

    [Fact]
    public void Parse_ValueStartingWithSingleDash_IsKeptAsValue()
    {
        var args = Args.Parse(["--offset", "-1"]);

        Assert.Equal("-1", args["offset"]);
    }

    [Fact]
    public void Parse_RepeatedKey_LastValueWins()
    {
        var args = Args.Parse(["--path", "./first", "--PATH", "./second"]);

        Assert.Equal("./second", Assert.Single(args).Value);
    }

    [Fact]
    public void Parse_KeyLookup_IsCaseInsensitive()
    {
        var args = Args.Parse(["--Embedding-Model", "bge-m3"]);

        Assert.Equal("bge-m3", args["embedding-model"]);
    }

    [Theory]
    [InlineData(new[] { "--pull-missing" }, true)]
    [InlineData(new[] { "--pull-missing", "true" }, true)]
    [InlineData(new[] { "--pull-missing", "YES" }, true)]
    [InlineData(new[] { "--pull-missing", "1" }, true)]
    [InlineData(new[] { "--pull-missing", "on" }, true)]
    [InlineData(new[] { "--pull-missing", "" }, true)]
    [InlineData(new[] { "--pull-missing", "unrecognised" }, true)]
    [InlineData(new[] { "--pull-missing", "false" }, false)]
    [InlineData(new[] { "--pull-missing", "No" }, false)]
    [InlineData(new[] { "--pull-missing", "0" }, false)]
    [InlineData(new[] { "--pull-missing", "OFF" }, false)]
    [InlineData(new[] { "--path", "./docs" }, false)]
    public void IsFlagSet_WithValue_ReturnsExpected(string[] values, bool expected)
    {
        Assert.Equal(expected, Args.Parse(values).IsFlagSet("pull-missing"));
    }
}
