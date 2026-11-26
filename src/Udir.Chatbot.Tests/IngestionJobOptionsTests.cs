extern alias Ingestion;

using Microsoft.EntityFrameworkCore;
using Ingestion::Udir.Chatbot.Ingestion.Data;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class IngestionJobOptionsTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task QueueUrlJobsAsync_MultipleExplicitOptions_PersistsEachJobAndEnqueuesIds(bool topLevelOnly)
    {
        await using var database = new IngestionTestDatabase();
        await database.InitializeAsync();
        int[] ids;
        await using (var db = database.CreateContext())
        {
            var created = await database.CreateService(db).QueueUrlJobsAsync(
                ["https://example.test/one", "https://example.test/two"], topLevelOnly, 7);
            ids = created.Select(job => job.Id).ToArray();
        }

        await using var reloaded = database.CreateContext();
        var rows = await reloaded.Jobs.AsNoTracking().OrderBy(job => job.Id).ToListAsync();
        Assert.Equal(["https://example.test/one", "https://example.test/two"], rows.Select(job => job.Source));
        Assert.All(rows, job =>
        {
            Assert.Equal(topLevelOnly, job.TopLevelOnly);
            Assert.Equal(7, job.MaxPages);
            Assert.Equal(IngestionJobStatus.Queued, job.Status);
            Assert.Equal(IngestionSourceType.Url, job.SourceType);
        });
        await IngestionTestDatabase.AssertQueuedAsync(database.Queue, ids);
    }

    [Fact]
    public async Task QueueUrlJobsAsync_OldCall_PersistsNullOverrides()
    {
        await using var database = new IngestionTestDatabase();
        await database.InitializeAsync();
        int id;
        await using (var db = database.CreateContext())
        {
            id = Assert.Single(await database.CreateService(db).QueueUrlJobsAsync(["https://example.test/"])).Id;
        }

        await using var reloaded = database.CreateContext();
        var job = await reloaded.Jobs.SingleAsync();
        Assert.Null(job.TopLevelOnly);
        Assert.Null(job.MaxPages);
        await IngestionTestDatabase.AssertQueuedAsync(database.Queue, id);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task QueueUrlJobsAsync_InvalidMaxPages_DoesNotTrackSaveOrEnqueueAnyJobs(int maxPages)
    {
        await using var database = new IngestionTestDatabase();
        await database.InitializeAsync();
        await using var db = database.CreateContext();
        var service = database.CreateService(db);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            service.QueueUrlJobsAsync(["https://example.test/one", "https://example.test/two"], false, maxPages));

        Assert.Empty(db.ChangeTracker.Entries<IngestionJob>());
        await using var reloaded = database.CreateContext();
        Assert.Empty(await reloaded.Jobs.ToListAsync());
        await IngestionTestDatabase.AssertQueuedAsync(database.Queue);
    }

    [Theory]
    [InlineData(false, 7, IngestionJobStatus.Succeeded)]
    [InlineData(true, 3, IngestionJobStatus.Failed)]
    [InlineData(null, null, IngestionJobStatus.Failed)]
    public async Task RerunAsync_CompletedJob_PreservesPersistedOverrides(
        bool? topLevelOnly, int? maxPages, IngestionJobStatus status)
    {
        await using var database = new IngestionTestDatabase();
        await database.InitializeAsync();
        int originalId;
        await using (var db = database.CreateContext())
        {
            var original = Assert.Single(await database.CreateService(db).QueueUrlJobsAsync(
                ["https://example.test/"], topLevelOnly, maxPages));
            original.Status = status;
            await db.SaveChangesAsync();
            originalId = original.Id;
        }

        int rerunId;
        await using (var db = database.CreateContext())
        {
            var rerun = await database.CreateService(db).RerunAsync(originalId);
            Assert.NotNull(rerun);
            rerunId = rerun.Id;
        }

        await using var reloaded = database.CreateContext();
        var rows = await reloaded.Jobs.OrderBy(job => job.Id).ToListAsync();
        Assert.Equal(2, rows.Count);
        Assert.Equal(status, rows[0].Status);
        Assert.Equal(topLevelOnly, rows[0].TopLevelOnly);
        Assert.Equal(maxPages, rows[0].MaxPages);
        Assert.Equal(rows[0].Source, rows[1].Source);
        Assert.Equal(topLevelOnly, rows[1].TopLevelOnly);
        Assert.Equal(maxPages, rows[1].MaxPages);
        Assert.Equal(IngestionJobStatus.Queued, rows[1].Status);
        Assert.NotEqual(originalId, rerunId);
        await IngestionTestDatabase.AssertQueuedAsync(database.Queue, originalId, rerunId);
    }
}
