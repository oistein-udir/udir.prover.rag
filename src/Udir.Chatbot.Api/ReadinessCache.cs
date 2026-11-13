using Udir.Chatbot.Infrastructure;

namespace Udir.Chatbot.Api;

/// <summary>
/// Shares one readiness report between callers for <see cref="TimeToLive"/> after it completes, so
/// frequent or concurrent <c>GET /health/ready</c> requests cannot flood Ollama and Qdrant with probes.
/// Concurrent callers while a probe runs share that probe.
/// </summary>
internal sealed class ReadinessCache(IServiceScopeFactory scopeFactory, TimeProvider timeProvider)
{
    public static readonly TimeSpan TimeToLive = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private Task<ReadinessReport>? _current;
    private DateTimeOffset _completedAt;

    /// <summary>
    /// Returns the cached report, or runs the probe when there is none, it is older than
    /// <see cref="TimeToLive"/>, or the last probe failed unexpectedly. <paramref name="cancellationToken"/>
    /// only stops waiting; it never cancels a probe other callers may share.
    /// </summary>
    public Task<ReadinessReport> GetReportAsync(CancellationToken cancellationToken)
    {
        Task<ReadinessReport> current;

        lock (_lock)
        {
            if (_current is null || (_current.IsCompleted && (!_current.IsCompletedSuccessfully || timeProvider.GetUtcNow() - _completedAt >= TimeToLive)))
            {
                _current = ProbeAsync();
            }

            current = _current;
        }

        return current.WaitAsync(cancellationToken);
    }

    private async Task<ReadinessReport> ProbeAsync()
    {
        // Yield so the probe never runs inside the lock.
        await Task.Yield();
        await using var scope = scopeFactory.CreateAsyncScope();
        var report = await scope.ServiceProvider.GetRequiredService<IReadinessProbe>().CheckAsync(CancellationToken.None);

        lock (_lock)
        {
            _completedAt = timeProvider.GetUtcNow();
        }

        return report;
    }
}
