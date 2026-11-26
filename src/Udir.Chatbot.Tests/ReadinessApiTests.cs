using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class ReadinessApiTests
{
    [Fact]
    public async Task GetReady_AllChecksHealthyInDevelopment_Returns200WithDescriptions()
    {
        await using var factory = new ChatbotApiFactory(Environments.Development);

        using var response = await factory.CreateClient().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Healthy", json.RootElement.GetProperty("status").GetString());
        var checks = json.RootElement.GetProperty("checks").EnumerateArray().ToArray();
        Assert.Equal(
            [ReadinessProbe.Checks.Ollama, ReadinessProbe.Checks.ChatModel, ReadinessProbe.Checks.EmbeddingModel, ReadinessProbe.Checks.Qdrant, ReadinessProbe.Checks.Collection],
            checks.Select(check => check.GetProperty("name").GetString()));
        Assert.All(checks, check => Assert.Equal("Healthy", check.GetProperty("status").GetString()));
        Assert.Equal(
            $"Collection '{TestEndpoints.Collection}' exists.",
            checks.Single(check => check.GetProperty("name").GetString() == ReadinessProbe.Checks.Collection).GetProperty("description").GetString());
    }

    [Fact]
    public async Task GetReady_CheckFailsInDevelopment_Returns503WithDescriptions()
    {
        await using var factory = new ChatbotApiFactory(Environments.Development);
        factory.ReadinessProbe.Report = StubReadinessProbe.CollectionMissingReport;

        using var response = await factory.CreateClient().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Unhealthy", json.RootElement.GetProperty("status").GetString());
        var collection = json.RootElement.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == ReadinessProbe.Checks.Collection);
        Assert.Equal("Unhealthy", collection.GetProperty("status").GetString());
        Assert.Equal(
            $"Collection '{TestEndpoints.Collection}' does not exist. Run the ingestion tool to create and populate it.",
            collection.GetProperty("description").GetString());
    }

    [Fact]
    public async Task GetReady_CheckFailsInProduction_Returns503WithDescriptions()
    {
        await using var factory = new ChatbotApiFactory(Environments.Production);
        factory.ReadinessProbe.Report = StubReadinessProbe.CollectionMissingReport;

        using var response = await factory.CreateClient().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("Unhealthy", json.RootElement.GetProperty("status").GetString());
        Assert.All(
            json.RootElement.GetProperty("checks").EnumerateArray(),
            check => Assert.Equal(["name", "status", "description"], check.EnumerateObject().Select(property => property.Name)));
        var collection = json.RootElement.GetProperty("checks").EnumerateArray()
            .Single(check => check.GetProperty("name").GetString() == ReadinessProbe.Checks.Collection);
        Assert.Equal(
            $"Collection '{TestEndpoints.Collection}' does not exist. Run the ingestion tool to create and populate it.",
            collection.GetProperty("description").GetString());
    }

    [Fact]
    public async Task GetReady_InProduction_IsAnonymous()
    {
        await using var factory = new ChatbotApiFactory(Environments.Production);

        using var response = await factory.CreateClient().GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GetReady_RepeatedRequests_ProbesOnceWithinCacheLifetime()
    {
        await using var factory = new ChatbotApiFactory(Environments.Development);
        using var client = factory.CreateClient();

        using var first = await client.GetAsync("/health/ready");
        using var second = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(1, factory.ReadinessProbe.CallCount);
    }
}
