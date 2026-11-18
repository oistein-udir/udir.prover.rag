using System.Security.Cryptography;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Udir.Chatbot.Ingestion.Data;
using Udir.Chatbot.Ingestion.Helpers;

namespace Udir.Chatbot.Ingestion.Services;

/// <summary>Creates, validates and re-runs ingestion jobs. Shared by the Razor Pages and the JSON API.</summary>
public sealed class IngestionJobService(
    IngestionDbContext db,
    IngestionQueue queue,
    IOptions<IngestionSettings> options,
    IWebHostEnvironment environment
)
{
    private static readonly string[] SupportedExtensions = [".pdf", ".eml", ".txt", ".md"];

    private readonly IngestionSettings _settings = options.Value;

    public static bool IsSupportedFile(string fileName) =>
        SupportedExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);

    public string ResolveHost(string? allowedHost) =>
        string.IsNullOrWhiteSpace(allowedHost) ? _settings.AllowedHost : allowedHost.Trim();

    public IReadOnlyList<string> ValidateUrls(IReadOnlyList<string> urls, string allowedHost)
    {
        var errors = new List<string>();

        if (Uri.CheckHostName(allowedHost) == UriHostNameType.Unknown)
        {
            errors.Add($"Allowed host '{allowedHost}' is not a valid host name.");
        }

        foreach (var url in urls)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            {
                errors.Add($"'{url}' is not an absolute http(s) URL.");
            }
            else if (
                !uri.Host.Equals(allowedHost, StringComparison.OrdinalIgnoreCase)
                && !uri.Host.EndsWith("." + allowedHost, StringComparison.OrdinalIgnoreCase)
            )
            {
                errors.Add($"'{url}' is outside the allowed host '{allowedHost}'.");
            }
        }

        return errors;
    }

    public async Task<IReadOnlyList<IngestionJob>> QueueUrlJobsAsync(IReadOnlyList<string> urls, string allowedHost)
    {
        var jobs = urls
            .Select(url => new IngestionJob
            {
                SourceType = IngestionSourceType.Url,
                Source = url,
                AllowedHost = allowedHost,
                Status = IngestionJobStatus.Queued,
                QueuedAt = DateTimeOffset.UtcNow,
            })
            .ToList();

        return await SaveAndEnqueueAsync(jobs);
    }

    /// <summary>Stores an uploaded file under a unique name and queues a file job for it.</summary>
    public async Task<IngestionJob> QueueFileAsync(IFormFile file, CancellationToken cancellationToken)
    {
        var directory = ResolvePath(_settings.UploadPath);
        Directory.CreateDirectory(directory);

        var storedPath = Path.Combine(directory, $"{Guid.NewGuid():N}{Path.GetExtension(file.FileName).ToLowerInvariant()}");

        await using (var target = File.Create(storedPath))
        await using (var source = file.OpenReadStream())
        {
            await source.CopyToAsync(target, cancellationToken);
        }

        string sha256;
        await using (var stored = File.OpenRead(storedPath))
        {
            sha256 = Convert.ToHexString(await SHA256.HashDataAsync(stored, cancellationToken)).ToLowerInvariant();
        }

        var job = new IngestionJob
        {
            SourceType = IngestionSourceType.File,
            Source = Path.GetFileName(file.FileName),
            StoredFilePath = storedPath,
            FileSize = file.Length,
            ContentType = file.ContentType,
            Sha256 = sha256,
            Status = IngestionJobStatus.Queued,
            QueuedAt = DateTimeOffset.UtcNow,
        };

        return (await SaveAndEnqueueAsync([job]))[0];
    }

    /// <summary>Queues a copy of a finished job. Returns null when the job does not exist or is still active.</summary>
    public async Task<IngestionJob?> RerunAsync(int id)
    {
        var source = await db.Jobs.FindAsync(id);

        if (source is null || source.Status is IngestionJobStatus.Queued or IngestionJobStatus.Running)
        {
            return null;
        }

        var job = new IngestionJob
        {
            SourceType = source.SourceType,
            Source = source.Source,
            StoredFilePath = source.StoredFilePath,
            FileSize = source.FileSize,
            ContentType = source.ContentType,
            Sha256 = source.Sha256,
            AllowedHost = source.AllowedHost,
            Status = IngestionJobStatus.Queued,
            QueuedAt = DateTimeOffset.UtcNow,
        };

        return (await SaveAndEnqueueAsync([job]))[0];
    }

    private async Task<IReadOnlyList<IngestionJob>> SaveAndEnqueueAsync(List<IngestionJob> jobs)
    {
        db.Jobs.AddRange(jobs);
        await db.SaveChangesAsync();

        foreach (var job in jobs)
        {
            queue.Enqueue(job.Id);
        }

        return jobs;
    }

    private string ResolvePath(string path) =>
        Path.IsPathRooted(path) ? path : Path.Combine(environment.ContentRootPath, path);
}
