using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Udir.Chatbot.Infrastructure;
using Udir.Chatbot.Ingestion.Data;
using Udir.Chatbot.Ingestion.Helpers;
using Udir.Chatbot.Ingestion.Services;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

var maxUploadBytes = configuration.GetValue("Ingestion:MaxUploadMegabytes", defaultValue: 100L) * 1024 * 1024;
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maxUploadBytes);
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = maxUploadBytes);

var sqlite = new SqliteConnectionStringBuilder(configuration.GetConnectionString("Ingestion") ?? "Data Source=data/ingestion.db");

if (!Path.IsPathRooted(sqlite.DataSource))
{
    sqlite.DataSource = Path.Combine(builder.Environment.ContentRootPath, sqlite.DataSource);
}

Directory.CreateDirectory(Path.GetDirectoryName(sqlite.DataSource)!);
builder.Services.AddDbContext<IngestionDbContext>(options => options.UseSqlite(sqlite.ConnectionString).EnableSensitiveDataLogging().EnableDetailedErrors());
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));

builder.Services.Configure<IngestionSettings>(configuration.GetSection(IngestionSettings.SectionName));

builder.Services.AddChatbotInfrastructure(configuration["Ollama:BaseUrl"] ?? IngestionOptions.Defaults.Ollama,
                                          configuration["Ollama:ChatModel"] ?? IngestionOptions.Defaults.ChatModel,
                                          configuration["Ollama:EmbeddingModel"] ?? IngestionOptions.Defaults.EmbeddingModel,
                                          configuration["Qdrant:Url"] ?? IngestionOptions.Defaults.Qdrant,
                                          configuration["Qdrant:Collection"] ?? IngestionOptions.Defaults.Collection,
                                          new RuntimeOptions(OllamaTimeoutSeconds: 600, QdrantTimeoutSeconds: 300));

builder.Services.AddRazorPages(options => options.Conventions.ConfigureFilter(new IgnoreAntiforgeryTokenAttribute()));
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton<IngestionQueue>();
builder.Services.AddScoped<IngestionService>();
builder.Services.AddScoped<IngestionJobService>();
builder.Services.AddHostedService<IngestionWorker>();

var app = builder.Build();

app.UseCors();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<IngestionDbContext>();
    await db.Database.EnsureCreatedAsync();
    await IngestionSchemaUpgrade.UpgradeAsync(db);
}

app.MapRazorPages();

app.MapGet("/api/jobs", async (IngestionDbContext db, CancellationToken cancellationToken) =>
               await db.Jobs.AsNoTracking().OrderByDescending(job => job.Id).Take(200).ToListAsync(cancellationToken));

app.MapPost("/api/jobs", async (CreateUrlJobsRequest request, IngestionJobService jobs) =>
{
    var urls = (request.Urls ?? []).Select(url => url.Trim()).Where(url => url.Length > 0).ToList();

    var errors = urls.Count == 0
        ? new List<string> { "At least one URL is required." }
        : IngestionJobService.ValidateUrls(urls).ToList();

    if (request.MaxPages is <= 0)
    {
        errors.Add("Maximum pages must be a positive integer.");
    }

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { errors });
    }

    var created = await jobs.QueueUrlJobsAsync(urls, request.TopLevelOnly, request.MaxPages);

    return Results.Accepted("/api/jobs", new { jobIds = created.Select(job => job.Id) });
});

app.Run();

internal sealed record CreateUrlJobsRequest(string[]? Urls, bool? TopLevelOnly = null, int? MaxPages = null);
