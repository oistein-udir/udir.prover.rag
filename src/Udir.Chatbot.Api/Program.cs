using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Udir.Chatbot.Infrastructure;
using Udir.Chatbot.Api;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;
var isDevelopment = builder.Environment.IsDevelopment();
var authDisabled = configuration.GetValue("Auth:Disabled", false);
AuthConfigurationGuard.Validate(authDisabled, builder.Environment.EnvironmentName);
builder.Services.AddSingleton(new ErrorDiagnosticsOptions(configuration.GetValue(ErrorDiagnosticsOptions.ConfigurationKey, isDevelopment)));
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
        .AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddRateLimiter(options =>
{
    // The default rejection status is 503, which the web client would confuse with an upstream outage.
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddFixedWindowLimiter("chat", limiter =>
    {
        limiter.PermitLimit = configuration.GetValue("RateLimit:PermitLimit", 20);
        limiter.Window = TimeSpan.FromMinutes(1);
        limiter.QueueLimit = 0;
    });
});
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    // Unhandled exceptions get a generic 500 body; with diagnostics enabled add the message (never the stack trace).
    if (context.Exception is { } exception
        && context.HttpContext.RequestServices.GetRequiredService<ErrorDiagnosticsOptions>().IncludeDiagnostics)
    {
        context.ProblemDetails.Detail ??= exception.Message;
        context.ProblemDetails.Extensions["exception"] = exception.GetType().FullName;
    }
});
if (!authDisabled)
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
    {
        configuration.GetSection("Authentication:JwtBearer").Bind(options);
    });
}

builder.Services.AddAuthorization();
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
if (authDisabled)
    app.Logger.LogWarning("AUTHENTICATION IS DISABLED. This is only safe for local development.");
// Registered first so unhandled exceptions become ProblemDetails in every environment, overriding the developer exception page.
// In Development, minimal APIs throw BadHttpRequestException for malformed bodies; keep its 400 instead of turning it into a 500.
app.UseExceptionHandler(new ExceptionHandlerOptions
{
    StatusCodeSelector = exception => exception is BadHttpRequestException badRequest
        ? badRequest.StatusCode
        : StatusCodes.Status500InternalServerError,
});
app.UseCors();
app.UseRateLimiter();
if (!authDisabled)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
app.MapGet("/health/ready", ReadinessEndpoint.HandleAsync).AllowAnonymous();
var chatEndpoint = app.MapPost("/api/chat", ChatEndpoint.HandleAsync).RequireRateLimiting("chat");
if (!authDisabled)
    chatEndpoint.RequireAuthorization();
app.Run();

public partial class Program;
