using BlogCms.Domain.Entities;
using BlogCms.Domain.Enums;
using BlogCms.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BlogCms.Infrastructure.Activity;

/// <summary>
/// Periodically flushes the buffered view counts from <see cref="IViewCounter"/>
/// into the database. Each article gets a single atomic counter update and a
/// single <see cref="ActivityLogEntry"/> with <c>Count = delta</c>, which keeps
/// the activity table small even under load.
/// </summary>
public sealed class ViewCountFlushService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IViewCounter _counter;
    private readonly ILogger<ViewCountFlushService> _logger;
    private readonly TimeSpan _interval;

    public ViewCountFlushService(
        IServiceScopeFactory scopeFactory,
        IViewCounter counter,
        IConfiguration configuration,
        ILogger<ViewCountFlushService> logger)
    {
        _scopeFactory = scopeFactory;
        _counter = counter;
        _logger = logger;

        var seconds = configuration.GetValue<int?>("ViewCounts:FlushSeconds") ?? 30;
        _interval = TimeSpan.FromSeconds(Math.Max(1, seconds));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_interval, stoppingToken);
            }
            catch (TaskCanceledException)
            {
                break;
            }

            await FlushAsync(stoppingToken);
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        // Final flush so a graceful shutdown does not lose the buffered counts.
        await FlushAsync(cancellationToken);
        await base.StopAsync(cancellationToken);
    }

    /// <summary>
    /// Flushes all currently buffered counts. Public so tests can trigger a
    /// flush deterministically without waiting for the timer.
    /// </summary>
    public async Task FlushAsync(CancellationToken cancellationToken = default)
    {
        var drained = _counter.Drain();
        if (drained.Count == 0)
        {
            return;
        }

        foreach (var (articleId, delta) in drained)
        {
            if (delta <= 0)
            {
                continue;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var updated = await IncrementViewCountAsync(db, articleId, (int)delta, cancellationToken);
                if (updated == 0)
                {
                    // Article was deleted in the meantime; drop the count.
                    continue;
                }

                db.ActivityLogEntries.Add(new ActivityLogEntry
                {
                    EventType = ActivityEventType.ArticleViewed,
                    ArticleId = articleId,
                    Count = (int)delta,
                    CreatedAt = DateTime.UtcNow
                });

                await db.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(
                    ex,
                    "Flushing {Count} view(s) for article {ArticleId} failed; re-queued for the next run.",
                    delta,
                    articleId);

                // Re-queue so the counts are not lost.
                _counter.Add(articleId, delta);
            }
        }
    }

    private static async Task<int> IncrementViewCountAsync(
        AppDbContext db, Guid articleId, int delta, CancellationToken cancellationToken)
    {
        if (db.Database.IsRelational())
        {
            return await db.Articles
                .Where(a => a.Id == articleId)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(a => a.ViewCount, a => a.ViewCount + delta),
                    cancellationToken);
        }

        // In-memory provider (tests) does not support ExecuteUpdate.
        var article = await db.Articles.FindAsync(new object[] { articleId }, cancellationToken);
        if (article is null)
        {
            return 0;
        }

        article.ViewCount += delta;
        return 1;
    }
}
