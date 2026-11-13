using System.Text.Json.Serialization;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Api;

/// <summary>
/// Handles <c>GET /health/ready</c>: 200 when every dependency of a chat request is in place,
/// otherwise 503.
/// </summary>
/// <remarks>
/// Both responses have the shape <c>{ "status": "Healthy" | "Unhealthy", "checks": [{ "name", "status" }] }</c>,
/// with the checks named and ordered as in <see cref="ReadinessProbe.Checks"/>. Each check also has a
/// <c>description</c> (which may contain model and collection names and upstream error messages) only
/// when <see cref="ErrorDiagnosticsOptions.IncludeDiagnostics"/> is set. Results are cached by
/// <see cref="ReadinessCache"/>.
/// </remarks>
internal static class ReadinessEndpoint
{
    private static readonly string Healthy = HealthStatus.Healthy.ToString();
    private static readonly string Unhealthy = HealthStatus.Unhealthy.ToString();

    public static async Task<IResult> HandleAsync(
        ReadinessCache cache,
        ErrorDiagnosticsOptions diagnostics,
        CancellationToken cancellationToken)
    {
        var report = await cache.GetReportAsync(cancellationToken);

        var response = new ReadinessResponse(
            ToStatus(report.IsReady),
            [
                .. report.Checks.Select(check => new ReadinessCheckResponse(
                    check.Name,
                    ToStatus(check.IsHealthy),
                    diagnostics.IncludeDiagnostics ? check.Description : null)),
            ]);

        return Results.Json(response, statusCode: report.IsReady ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
    }

    private static string ToStatus(bool isHealthy) => isHealthy ? Healthy : Unhealthy;

    private sealed record ReadinessResponse(string Status, IReadOnlyList<ReadinessCheckResponse> Checks);

    private sealed record ReadinessCheckResponse(
        string Name,
        string Status,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description);
}
