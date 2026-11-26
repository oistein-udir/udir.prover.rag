extern alias Ingestion;

using System.Data;
using Microsoft.EntityFrameworkCore;
using Ingestion::Udir.Chatbot.Ingestion.Data;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class IngestionSchemaUpgradeTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task UpgradeAsync_LegacyOrPartialSchema_PreservesExistingRowsAndAddsNullableColumns(
        bool missingTopLevelOnly, bool missingMaxPages)
    {
        await using var database = new IngestionTestDatabase();
        await database.InitializeAsync();
        var queuedAt = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
        int id;
        await using (var oldDb = database.CreateContext())
        {
            var original = new IngestionJob
            {
                Source = "https://example.test/legacy",
                SourceType = IngestionSourceType.Url,
                Status = IngestionJobStatus.Failed,
                QueuedAt = queuedAt,
                DocumentsProcessed = 2,
                ChunksCreated = 4,
                ErrorMessage = "Preserve this history",
                TopLevelOnly = false,
                MaxPages = 17
            };
            oldDb.Jobs.Add(original);
            await oldDb.SaveChangesAsync();
            id = original.Id;
            // Reproduce pre-upgrade schemas using SQLite DDL, not EF's in-memory provider.
            if (missingTopLevelOnly)
                await oldDb.Database.ExecuteSqlRawAsync("ALTER TABLE Jobs DROP COLUMN TopLevelOnly;");
            if (missingMaxPages)
                await oldDb.Database.ExecuteSqlRawAsync("ALTER TABLE Jobs DROP COLUMN MaxPages;");
        }

        await using (var upgradeDb = database.CreateContext())
        {
            Assert.False(await upgradeDb.Database.EnsureCreatedAsync());
            await IngestionSchemaUpgrade.UpgradeAsync(upgradeDb);
            await IngestionSchemaUpgrade.UpgradeAsync(upgradeDb);
            Assert.Equal(ConnectionState.Closed, upgradeDb.Database.GetDbConnection().State);
        }

        await using var reloaded = database.CreateContext();
        var job = await reloaded.Jobs.SingleAsync();
        Assert.Equal(id, job.Id);
        Assert.Equal("https://example.test/legacy", job.Source);
        Assert.Equal(IngestionSourceType.Url, job.SourceType);
        Assert.Equal(IngestionJobStatus.Failed, job.Status);
        Assert.Equal(queuedAt, job.QueuedAt);
        Assert.Equal(2, job.DocumentsProcessed);
        Assert.Equal(4, job.ChunksCreated);
        Assert.Equal("Preserve this history", job.ErrorMessage);
        Assert.Equal(missingTopLevelOnly ? null : (bool?)false, job.TopLevelOnly);
        Assert.Equal(missingMaxPages ? null : (int?)17, job.MaxPages);
        await AssertNullableColumnsAsync(reloaded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpgradeAsync_FreshSchema_IsIdempotentAndPreservesConnectionOwnership(bool alreadyOpen)
    {
        await using var database = new IngestionTestDatabase();
        await database.InitializeAsync();
        await using var db = database.CreateContext();
        if (alreadyOpen)
            await db.Database.OpenConnectionAsync();

        await IngestionSchemaUpgrade.UpgradeAsync(db);
        await IngestionSchemaUpgrade.UpgradeAsync(db);

        Assert.Equal(alreadyOpen ? ConnectionState.Open : ConnectionState.Closed, db.Database.GetDbConnection().State);
        Assert.Empty(await db.Jobs.ToListAsync());
        await AssertNullableColumnsAsync(db);
    }

    private static async Task AssertNullableColumnsAsync(IngestionDbContext db)
    {
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "PRAGMA table_info('Jobs');";
        await using var reader = await command.ExecuteReaderAsync();
        var columns = new List<(string Name, string Type, long NotNull)>();
        while (await reader.ReadAsync())
            columns.Add((reader.GetString(1), reader.GetString(2), reader.GetInt64(3)));
        foreach (var name in new[] { "TopLevelOnly", "MaxPages" })
        {
            var column = Assert.Single(columns, column => column.Name == name);
            Assert.Equal("INTEGER", column.Type);
            Assert.Equal(0, column.NotNull);
        }
    }
}
