namespace Udir.Chatbot.Ingestion.Data;

public enum IngestionSourceType
{
    Url,
    File
}

public enum IngestionJobStatus
{
    Queued,
    Running,
    Succeeded,
    Failed
}

public sealed class IngestionJob
{
    public int Id { get; set; }

    public IngestionSourceType SourceType { get; set; }

    /// <summary>The URL for URL jobs, or the original file name for file jobs.</summary>
    public string Source { get; set; } = string.Empty;

    public bool? TopLevelOnly { get; set; }

    public int? MaxPages { get; set; }

    public string? StoredFilePath { get; set; }

    public long? FileSize { get; set; }

    public string? ContentType { get; set; }

    public string? Sha256 { get; set; }

    public IngestionJobStatus Status { get; set; }

    public DateTimeOffset QueuedAt { get; set; }

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public TimeSpan? Duration { get; set; }

    /// <summary>Pages for URL jobs, files for file jobs.</summary>
    public int DocumentsProcessed { get; set; }

    public int ChunksCreated { get; set; }

    public string? ErrorMessage { get; set; }
}
