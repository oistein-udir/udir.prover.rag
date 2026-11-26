using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Udir.Chatbot.Ingestion.Data;

public static class IngestionSchemaUpgrade
{
    public static async Task UpgradeAsync(IngestionDbContext db, CancellationToken cancellationToken = default)
    {
        var connection = (SqliteConnection)db.Database.GetDbConnection();
        var closeConnection = connection.State != ConnectionState.Open;

        if (closeConnection)
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
        }

        try
        {
            // Acquire the write lock before inspecting columns so concurrent upgrades cannot race.
            await using var transaction = connection.BeginTransaction(deferred: false);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "PRAGMA table_info('Jobs');";

            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    columns.Add(reader.GetString(1));
                }
            }

            if (!columns.Contains("TopLevelOnly"))
            {
                command.CommandText = "ALTER TABLE \"Jobs\" ADD COLUMN \"TopLevelOnly\" INTEGER NULL;";
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            if (!columns.Contains("MaxPages"))
            {
                command.CommandText = "ALTER TABLE \"Jobs\" ADD COLUMN \"MaxPages\" INTEGER NULL;";
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            if (closeConnection)
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }
}
