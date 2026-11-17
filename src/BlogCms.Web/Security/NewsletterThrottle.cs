using Microsoft.Extensions.Caching.Memory;

namespace BlogCms.Web.Security;

/// <summary>
/// Limits how many newsletter sign-up attempts a single client may make in a
/// short window. Together with the captcha and the honeypot this keeps the
/// double-opt-in form from being abused to send confirmation mails to arbitrary
/// addresses.
/// </summary>
public interface INewsletterThrottle
{
    /// <summary>
    /// Registers an attempt for the given client key (usually the IP address).
    /// Returns <c>false</c> when the limit is exhausted.
    /// </summary>
    bool TryAcquire(string? clientKey);
}

/// <summary>
/// In-memory implementation backed by <see cref="IMemoryCache"/>: at most three
/// attempts per client within one minute.
/// </summary>
public sealed class MemoryCacheNewsletterThrottle : INewsletterThrottle
{
    private const int MaxPerWindow = 3;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly IMemoryCache _cache;

    public MemoryCacheNewsletterThrottle(IMemoryCache cache)
    {
        _cache = cache;
    }

    public bool TryAcquire(string? clientKey)
    {
        var key = $"newsletter-throttle:{clientKey ?? "unknown"}";
        var attempts = _cache.Get<int?>(key) ?? 0;

        if (attempts >= MaxPerWindow)
        {
            return false;
        }

        _cache.Set(key, attempts + 1, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = Window,
            Size = 1
        });

        return true;
    }
}
