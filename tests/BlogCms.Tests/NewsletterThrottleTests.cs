using BlogCms.Web.Security;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace BlogCms.Tests;

public class NewsletterThrottleTests
{
    private static MemoryCacheNewsletterThrottle Create() =>
        new(new MemoryCache(new MemoryCacheOptions()));

    [Fact]
    public void TryAcquire_AllowsThreeAttemptsThenBlocks()
    {
        var throttle = Create();

        Assert.True(throttle.TryAcquire("203.0.113.7"));
        Assert.True(throttle.TryAcquire("203.0.113.7"));
        Assert.True(throttle.TryAcquire("203.0.113.7"));
        Assert.False(throttle.TryAcquire("203.0.113.7"));
    }

    [Fact]
    public void TryAcquire_IsPerClient()
    {
        var throttle = Create();

        Assert.True(throttle.TryAcquire("203.0.113.7"));
        Assert.True(throttle.TryAcquire("203.0.113.7"));
        Assert.True(throttle.TryAcquire("203.0.113.7"));
        Assert.False(throttle.TryAcquire("203.0.113.7"));

        // A different client has its own budget.
        Assert.True(throttle.TryAcquire("198.51.100.9"));
    }
}
