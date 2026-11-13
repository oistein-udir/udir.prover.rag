namespace Udir.Chatbot.Api;

/// <summary>
/// Whether error responses include operator diagnostics. Configured with
/// <c>Errors:IncludeDiagnostics</c>; defaults to <c>true</c> in the Development environment and
/// <c>false</c> everywhere else.
/// </summary>
/// <remarks>
/// When <see cref="IncludeDiagnostics"/> is <c>false</c>, upstream failures expose only their stable
/// <c>code</c>, <c>title</c>, <c>status</c> and a generic <c>detail</c>, unhandled exceptions expose no
/// exception message or type, and <c>GET /health/ready</c> omits check descriptions. When it is
/// <c>true</c>, responses also carry internal URLs, model and collection names, commands and upstream
/// error messages. Server logs always contain the full diagnostics.
/// </remarks>
internal sealed record ErrorDiagnosticsOptions(bool IncludeDiagnostics)
{
    public const string ConfigurationKey = "Errors:IncludeDiagnostics";
}
