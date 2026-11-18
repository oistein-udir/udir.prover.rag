using Udir.Chatbot.Ingestion.Helpers;

namespace Udir.Chatbot.Ingestion.Services;

public sealed class IngestionSettings
{
    public const string SectionName = "Ingestion";

    public string AllowedHost { get; set; } = IngestionOptions.Defaults.AllowedHost;

    public int MaxPages { get; set; } = 250;

    /// <summary>When false, only the seed URL of a URL job is fetched (matches the former CLI behaviour).</summary>
    public bool FollowLinks { get; set; }

    public bool PullMissing { get; set; }

    public string UploadPath { get; set; } = "data/uploads";

    public int MaxUploadMegabytes { get; set; } = 100;
}
