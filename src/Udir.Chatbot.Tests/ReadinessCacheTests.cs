using Microsoft.Extensions.DependencyInjection;
using Udir.Chatbot.Api;
using Udir.Chatbot.Infrastructure;
using Xunit;

namespace Udir.Chatbot.Tests;

public sealed class ReadinessCacheTests
{
    private readonly StubReadinessProbe _probe = new();
    private readonly ManualTimeProvider _time = new();

    [Fact]
    public async Task GetReportAsync_WithinTimeToLive_ReusesReport()
    {
        var cache = CreateCache();

        var first = await cache.GetReportAsync(CancellationToken.None);
        _time.Advance(ReadinessCache.TimeToLive - TimeSpan.FromMilliseconds(1));
        var second = await cache.GetReportAsync(CancellationToken.None);

        Assert.Same(first, second);
        Assert.Equal(1, _probe.CallCount);
    }

    [Fact]
    public async Task GetReportAsync_AfterTimeToLive_ProbesAgain()
    {
        var cache = CreateCache();

        await cache.GetReportAsync(CancellationToken.None);
        _time.Advance(ReadinessCache.TimeToLive);
        await cache.GetReportAsync(CancellationToken.None);

        Assert.Equal(2, _probe.CallCount);
    }

    [Fact]
    public async Task GetReportAsync_ConcurrentCallers_ShareOneProbe()
    {
        var release = new TaskCompletionSource<ReadinessReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _probe.Check = _ => release.Task;
        var cache = CreateCache();

        var first = cache.GetReportAsync(CancellationToken.None);
        var second = cache.GetReportAsync(CancellationToken.None);
        release.SetResult(StubReadinessProbe.ReadyReport);

        Assert.Same(await first, await second);
        Assert.Equal(1, _probe.CallCount);
    }

    [Fact]
    public async Task GetReportAsync_ProbeFailedUnexpectedly_ProbesAgainOnNextCall()
    {
        _probe.Check = _ => Task.FromException<ReadinessReport>(new InvalidOperationException("bug"));
        var cache = CreateCache();

        await Assert.ThrowsAsync<InvalidOperationException>(() => cache.GetReportAsync(CancellationToken.None));
        _probe.Check = null;
        var report = await cache.GetReportAsync(CancellationToken.None);

        Assert.True(report.IsReady);
        Assert.Equal(2, _probe.CallCount);
    }

    [Fact]
    public async Task GetReportAsync_CallerCancelled_DoesNotCancelSharedProbe()
    {
        var release = new TaskCompletionSource<ReadinessReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _probe.Check = _ => release.Task;
        var cache = CreateCache();
        using var cts = new CancellationTokenSource();

        var cancelled = cache.GetReportAsync(cts.Token);
        var other = cache.GetReportAsync(CancellationToken.None);
        await cts.CancelAsync();
        release.SetResult(StubReadinessProbe.ReadyReport);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.True((await other).IsReady);
        Assert.Equal(1, _probe.CallCount);
    }

    private ReadinessCache CreateCache()
    {
        var services = new ServiceCollection().AddSingleton<IReadinessProbe>(_probe).BuildServiceProvider();

        return new ReadinessCache(services.GetRequiredService<IServiceScopeFactory>(), _time);
    }
}
