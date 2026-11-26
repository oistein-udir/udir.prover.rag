extern alias Ingestion;

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Ingestion::Udir.Chatbot.Ingestion.Data;
using Ingestion::Udir.Chatbot.Ingestion.Services;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class IngestionHttpOptionsTests
{
    [Theory]
    [InlineData(false, 23)]
    [InlineData(true, 41)]
    public async Task GetIndex_ConfiguredDefaults_RendersGlobalCrawlOptions(bool followLinks, int maxPages)
    {
        await using var database = new IngestionTestDatabase();
        await using var factory = new IngestionFactory(database, followLinks, maxPages);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var response = await client.GetAsync("/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        var checkbox = Regex.Match(html, @"<input\b[^>]*\bid=""TopLevelOnly""[^>]*>");
        var maximum = Regex.Match(html, @"<input\b[^>]*\bid=""MaxPages""[^>]*>");
        Assert.True(checkbox.Success);
        Assert.True(maximum.Success);
        Assert.Equal(!followLinks, checkbox.Value.Contains("checked=\"checked\"", StringComparison.Ordinal));
        Assert.Contains($"value=\"{maxPages}\"", maximum.Value);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("not-a-number")]
    public async Task PostUrls_InvalidMaxPages_RendersValidationWithoutSavingOrEnqueueing(string maxPages)
    {
        await using var database = new IngestionTestDatabase();
        await using var factory = new IngestionFactory(database);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var content = UrlForm(maxPages);

        using var response = await client.PostAsync("/?handler=Urls", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("field-validation-error", await response.Content.ReadAsStringAsync());
        Assert.Empty(await LoadJobsAsync(factory));
        await AssertQueuedAsync(factory);
    }

    [Fact]
    public async Task PostUrls_UncheckedTopLevelOnlyAndValidMaximum_PersistsFalseForEveryUrl()
    {
        await using var database = new IngestionTestDatabase();
        await using var factory = new IngestionFactory(database, followLinks: false);
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var content = UrlForm("7");

        using var response = await client.PostAsync("/?handler=Urls", content);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        var rows = await LoadJobsAsync(factory);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, job =>
        {
            Assert.Equal(false, job.TopLevelOnly);
            Assert.Equal(7, job.MaxPages);
        });
        await AssertQueuedAsync(factory, rows.Select(job => job.Id).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PostApi_ExplicitOptions_PropagatesOptionsForEveryUrl(bool topLevelOnly)
    {
        await using var database = new IngestionTestDatabase();
        await using var factory = new IngestionFactory(database, followLinks: false);
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/jobs", new
        {
            urls = new[] { "https://example.test/one", "https://example.test/two" },
            topLevelOnly,
            maxPages = 7
        });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var rows = await LoadJobsAsync(factory);
        Assert.Equal(2, rows.Count);
        Assert.All(rows, job =>
        {
            Assert.Equal(topLevelOnly, job.TopLevelOnly);
            Assert.Equal(7, job.MaxPages);
        });
        await AssertQueuedAsync(factory, rows.Select(job => job.Id).ToArray());
    }

    [Fact]
    public async Task PostApi_OmittedOptions_PersistsNullInsteadOfGlobalDefaults()
    {
        await using var database = new IngestionTestDatabase();
        await using var factory = new IngestionFactory(database, followLinks: false, maxPages: 23);
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/jobs", new { urls = new[] { "https://example.test/" } });

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = Assert.Single(await LoadJobsAsync(factory));
        Assert.Null(job.TopLevelOnly);
        Assert.Null(job.MaxPages);
        await AssertQueuedAsync(factory, job.Id);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("\"not-a-number\"")]
    public async Task PostApi_InvalidMaxPages_ReturnsBadRequestWithoutSavingOrEnqueueing(string maxPagesJson)
    {
        await using var database = new IngestionTestDatabase();
        await using var factory = new IngestionFactory(database);
        using var client = factory.CreateClient();
        using var content = new StringContent(
            $$"""{"urls":["https://example.test/one","https://example.test/two"],"topLevelOnly":false,"maxPages":{{maxPagesJson}}}""",
            Encoding.UTF8, "application/json");

        using var response = await client.PostAsync("/api/jobs", content);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await LoadJobsAsync(factory));
        await AssertQueuedAsync(factory);
    }

    private static FormUrlEncodedContent UrlForm(string maxPages) => new(new Dictionary<string, string>
    {
        ["Urls"] = "https://example.test/one\nhttps://example.test/two",
        // The Razor checkbox's hidden input posts false when unchecked.
        ["TopLevelOnly"] = "false",
        ["MaxPages"] = maxPages
    });

    private static async Task<List<IngestionJob>> LoadJobsAsync(IngestionFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IngestionDbContext>()
            .Jobs.AsNoTracking().OrderBy(job => job.Id).ToListAsync();
    }

    private static async Task AssertQueuedAsync(IngestionFactory factory, params int[] expectedIds)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await IngestionTestDatabase.AssertQueuedAsync(
            scope.ServiceProvider.GetRequiredService<IngestionQueue>(), expectedIds);
    }

    private sealed class IngestionFactory(IngestionTestDatabase database, bool followLinks = false, int maxPages = 23)
        : WebApplicationFactory<IngestionDbContext>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("ConnectionStrings:Ingestion", database.ConnectionString);
            builder.UseSetting("Ingestion:FollowLinks", followLinks.ToString());
            builder.UseSetting("Ingestion:MaxPages", maxPages.ToString());
            builder.ConfigureTestServices(services =>
            {
                // Exercise real HTTP handlers and SQLite without starting external-service ingestion.
                var worker = services.Single(service => service.ImplementationType == typeof(IngestionWorker));
                services.Remove(worker);
            });
        }
    }
}
