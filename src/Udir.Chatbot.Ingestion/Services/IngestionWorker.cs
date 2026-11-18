using Microsoft.EntityFrameworkCore;
using Udir.Chatbot.Ingestion.Data;

namespace Udir.Chatbot.Ingestion.Services;

/// <summary>Processes queued jobs one at a time. Jobs interrupted by a restart are re-queued on startup.</summary>
public sealed class IngestionWorker(
    IServiceScopeFactory scopes,
    IngestionQueue queue,
    ILogger<IngestionWorker> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RequeueUnfinishedJobsAsync(stoppingToken);

        await foreach (var jobId in queue.ReadAllAsync(stoppingToken))
        {
            await ProcessJobAsync(jobId, stoppingToken);
        }
    }

    private async Task RequeueUnfinishedJobsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IngestionDbContext>();

        var interrupted = await db.Jobs.Where(job => job.Status == IngestionJobStatus.Running).ToListAsync(cancellationToken);

        foreach (var job in interrupted)
        {
            job.Status = IngestionJobStatus.Queued;
            job.StartedAt = null;
        }

        await db.SaveChangesAsync(cancellationToken);

        var pendingIds = await db.Jobs
            .Where(job => job.Status == IngestionJobStatus.Queued)
            .OrderBy(job => job.Id)
            .Select(job => job.Id)
            .ToListAsync(cancellationToken);

        foreach (var id in pendingIds)
        {
            queue.Enqueue(id);
        }

        logger.LogInformation("Queued {Count} pending ingestion job(s) at startup.", pendingIds.Count);
    }

    private async Task ProcessJobAsync(int jobId, CancellationToken stoppingToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IngestionDbContext>();
        var service = scope.ServiceProvider.GetRequiredService<IngestionService>();

        var job = await db.Jobs.FindAsync([jobId], stoppingToken);

        // Skips duplicates (e.g. a job queued again at startup while already running).
        if (job is null || job.Status != IngestionJobStatus.Queued)
        {
            return;
        }

        job.Status = IngestionJobStatus.Running;
        job.StartedAt = DateTimeOffset.UtcNow;
        job.CompletedAt = null;
        job.Duration = null;
        job.ErrorMessage = null;
        job.DocumentsProcessed = 0;
        job.ChunksCreated = 0;
        await db.SaveChangesAsync(stoppingToken);

        try
        {
            var (documents, chunks) = await service.ProcessAsync(job, stoppingToken);

            job.DocumentsProcessed = documents;
            job.ChunksCreated = chunks;
            job.Status = IngestionJobStatus.Succeeded;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down: put the job back so it runs again on the next start.
            job.Status = IngestionJobStatus.Queued;
            job.StartedAt = null;
            await db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Ingestion job {JobId} failed.", job.Id);
            job.Status = IngestionJobStatus.Failed;
            job.ErrorMessage = ex.Message;
        }

        job.CompletedAt = DateTimeOffset.UtcNow;
        job.Duration = job.CompletedAt - job.StartedAt;
        await db.SaveChangesAsync(CancellationToken.None);
    }
}
