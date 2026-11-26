extern alias Ingestion;

using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Ingestion::Udir.Chatbot.Ingestion.Data;
using Ingestion::Udir.Chatbot.Ingestion.Services;
using Xunit;

namespace Udir.Chatbot.Tests;

internal sealed class IngestionTestDatabase : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"ingestion-tests-{Guid.NewGuid():N}");

    public IngestionTestDatabase()
    {
        Directory.CreateDirectory(_directory);
    }

    public string ConnectionString => $"Data Source={Path.Combine(_directory, "jobs.db")};Pooling=False";

    public IngestionQueue Queue { get; } = new();

    public IngestionDbContext CreateContext() => new(
        new DbContextOptionsBuilder<IngestionDbContext>().UseSqlite(ConnectionString).Options);

    public IngestionJobService CreateService(IngestionDbContext db) => new(
        db, Queue, Options.Create(new IngestionSettings()), new TestEnvironment());

    public async Task InitializeAsync()
    {
        await using var db = CreateContext();
        await db.Database.EnsureCreatedAsync();
    }

    public static async Task AssertQueuedAsync(IngestionQueue queue, params int[] expectedIds)
    {
        // A sentinel makes absence checks deterministic: no timeout or background reader.
        queue.Enqueue(-1);
        await using var reader = queue.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();
        foreach (var id in expectedIds.Append(-1))
        {
            var next = reader.MoveNextAsync();
            Assert.True(next.IsCompleted, "Expected a queued job or the sentinel immediately.");
            Assert.True(await next);
            Assert.Equal(id, reader.Current);
        }
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_directory, recursive: true);
        return ValueTask.CompletedTask;
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "IngestionTests";
        public string EnvironmentName { get; set; } = "Testing";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }
}
