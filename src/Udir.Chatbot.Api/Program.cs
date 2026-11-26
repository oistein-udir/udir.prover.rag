using Microsoft.Extensions.DependencyInjection.Extensions;
using Udir.Chatbot.Infrastructure;
using Udir.Chatbot.Api;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    // Unhandled exceptions expose the full exception, its type and its stack trace.
    if (context.Exception is { } exception)
    {
        context.ProblemDetails.Detail = exception.ToString();
        context.ProblemDetails.Extensions["exception"] = exception.GetType().FullName;
        context.ProblemDetails.Extensions["stackTrace"] = exception.StackTrace;
    }
});

builder.Services.AddChatbotInfrastructure(
    configuration["Ollama:BaseUrl"] ?? "http://localhost:11434",
    configuration["Ollama:ChatModel"] ?? "llama3.1:8b",
    configuration["Ollama:EmbeddingModel"] ?? "bge-m3",
    configuration["Qdrant:Url"] ?? "http://localhost:6333",
    configuration["Qdrant:Collection"] ?? "udir-praver",
    new RuntimeOptions(
        OllamaTimeoutSeconds: configuration.GetValue("Ollama:TimeoutSeconds", 300),
        QdrantTimeoutSeconds: configuration.GetValue("Qdrant:TimeoutSeconds", 30),
        TopK: configuration.GetValue("Retrieval:TopK", 3),
        KeepAlive: configuration.GetValue("Ollama:KeepAlive", "-1m")!,
        NumCtx: configuration.GetValue("Ollama:NumCtx", 4096),
        NumPredict: configuration.GetValue("Ollama:NumPredict", 512),
        WarmUpOnStartup: configuration.GetValue("Ollama:WarmUpOnStartup", true)));
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ReadinessCache>();
builder.Services.AddHostedService<StartupReadinessCheck>();
builder.Services.AddHostedService<ModelWarmUp>();

var app = builder.Build();
// Registered first so unhandled exceptions become ProblemDetails in every environment, overriding the developer exception page.
// In Development, minimal APIs throw BadHttpRequestException for malformed bodies; keep its 400 instead of turning it into a 500.
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = exception => exception is BadHttpRequestException badRequest
        ? badRequest.StatusCode
        : StatusCodes.Status500InternalServerError,
});
app.UseCors();

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
app.MapGet("/health/ready", ReadinessEndpoint.HandleAsync);
app.MapPost("/api/chat", ChatEndpoint.HandleAsync);
app.Run();

public partial class Program;
