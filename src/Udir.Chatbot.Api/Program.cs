using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Udir.Chatbot.Core;
using Udir.Chatbot.Infrastructure;
using Udir.Chatbot.Api;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;
var authDisabled = configuration.GetValue("Auth:Disabled", false);
AuthConfigurationGuard.Validate(authDisabled, builder.Environment.EnvironmentName);
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
        .AllowAnyHeader().AllowAnyMethod()));
builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("chat", limiter =>
{
    limiter.PermitLimit = configuration.GetValue("RateLimit:PermitLimit", 20);
    limiter.Window = TimeSpan.FromMinutes(1);
    limiter.QueueLimit = 0;
}));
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
    configuration["Qdrant:Collection"] ?? "udir-praver");

var app = builder.Build();
if (authDisabled)
    app.Logger.LogWarning("AUTHENTICATION IS DISABLED. This is only safe for local development.");
app.UseCors();
app.UseRateLimiter();
if (!authDisabled)
{
    app.UseAuthentication();
    app.UseAuthorization();
}

app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
var chatEndpoint = app.MapPost("/api/chat",
    async Task<IResult> (ChatRequest request, IChatService chat, HttpContext context) =>
    {
        if (string.IsNullOrWhiteSpace(request.Message))
            return Results.BadRequest(new { error = "Message is required." });

        context.Response.Headers.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache";
        await foreach (var token in chat.StreamAsync(request, context.RequestAborted))
        {
            await context.Response.WriteAsync($"event: token\ndata: {JsonSerializer.Serialize(token)}\n\n",
                context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
        }

        await context.Response.WriteAsync($"event: sources\ndata: {JsonSerializer.Serialize(chat.LastSources)}\n\n",
            context.RequestAborted);
        await context.Response.Body.FlushAsync(context.RequestAborted);
        return Results.Empty;
    }).RequireRateLimiting("chat");
if (!authDisabled)
    chatEndpoint.RequireAuthorization();
app.Run();

public partial class Program;
