using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Udir.Chatbot.Api;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class StartupReadinessCheckTests
{
    private readonly StubReadinessProbe _probe = new();
    private readonly ListLogger<StartupReadinessCheck> _logger = new();

    [Fact]
    public async Task ExecuteAsync_ProbeThrows_LogsWarningAndCompletesWithoutFaulting()
    {
        _probe.Check = _ => throw new InvalidOperationException("bug");

        await RunAsync();

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Equal("Readiness check at startup failed unexpectedly.", entry.Message);
        Assert.IsType<InvalidOperationException>(entry.Exception);
    }

    [Fact]
    public async Task ExecuteAsync_CheckFails_LogsWarningForFailedCheck()
    {
        _probe.Report = StubReadinessProbe.CollectionMissingReport;

        await RunAsync();

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.StartsWith(
            $"Readiness check '{ReadinessProbe.Checks.Collection}' failed: Collection '{TestEndpoints.Collection}' does not exist.",
            entry.Message);
    }

    [Fact]
    public async Task ExecuteAsync_AllChecksHealthy_LogsInformation()
    {
        await RunAsync();

        var entry = Assert.Single(_logger.Entries);
        Assert.Equal(LogLevel.Information, entry.Level);
    }

    private async Task RunAsync()
    {
        var services = new ServiceCollection().AddSingleton<IReadinessProbe>(_probe).BuildServiceProvider();
        using var check = new StartupReadinessCheck(services.GetRequiredService<IServiceScopeFactory>(), TestEndpoints.Endpoints, _logger);

        await check.StartAsync(CancellationToken.None);
        await check.ExecuteTask!;

        Assert.True(check.ExecuteTask.IsCompletedSuccessfully);
    }
}
