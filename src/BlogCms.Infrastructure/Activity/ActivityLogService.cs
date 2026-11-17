using BlogCms.Domain.Entities;
using BlogCms.Domain.Enums;
using BlogCms.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace BlogCms.Infrastructure.Activity;

/// <summary>
/// Append-only activity log backed by a single <see cref="ActivityLogEntry"/> table.
/// </summary>
public sealed class ActivityLogService : IActivityLogService
{
    private readonly AppDbContext _db;

    public ActivityLogService(AppDbContext db)
    {
        _db = db;
    }

    public async Task LogArticleViewAsync(
        Guid articleId, Guid? userId, string? ipAddress, CancellationToken cancellationToken = default)
    {
        // Denormalisierter Zähler für Sortierung und Badges der Landing Page
        // (Article.ViewCount). Der Zähler wird im selben SaveChanges wie das
        // Event gespeichert — eine Transaktion, kein Auseinanderlaufen.
        var article = await _db.Articles.FindAsync(new object[] { articleId }, cancellationToken);
        if (article is not null)
        {
            article.ViewCount++;
        }

        await AddAsync(ActivityEventType.ArticleViewed, articleId, null, null, userId, ipAddress, cancellationToken);
    }

    public Task LogArticleCreatedAsync(
        Guid articleId, Guid? userId, string? ipAddress, CancellationToken cancellationToken = default)
        => AddAsync(ActivityEventType.ArticleCreated, articleId, null, null, userId, ipAddress, cancellationToken);

    public Task LogCommentCreatedAsync(
        Guid articleId, Guid commentId, Guid? userId, string? ipAddress,
        CancellationToken cancellationToken = default)
        => AddAsync(ActivityEventType.CommentCreated, articleId, commentId, null, userId, ipAddress, cancellationToken);

    public Task LogArticleRatedAsync(
        Guid articleId, RatingValue value, Guid? userId, string? ipAddress,
        CancellationToken cancellationToken = default)
        => AddAsync(ActivityEventType.ArticleRated, articleId, null, value, userId, ipAddress, cancellationToken);

    private async Task AddAsync(
        ActivityEventType eventType, Guid? articleId, Guid? commentId, RatingValue? ratingValue,
        Guid? userId, string? ipAddress, CancellationToken cancellationToken)
    {
        _db.ActivityLogEntries.Add(new ActivityLogEntry
        {
            EventType = eventType,
            ArticleId = articleId,
            CommentId = commentId,
            RatingValue = ratingValue,
            UserId = userId,
            IpAddress = string.IsNullOrWhiteSpace(ipAddress) ? null : ipAddress,
            CreatedAt = DateTime.UtcNow
        });

        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<ActivityOverview> GetOverviewAsync(
        DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        // Aggregate in the database: only the small result sets are materialised.
        var range = _db.ActivityLogEntries
            .AsNoTracking()
            .Where(e => e.CreatedAt >= fromUtc && e.CreatedAt < toUtc);

        var totals = await range
            .GroupBy(e => e.EventType)
            .Select(g => new { EventType = g.Key, Count = g.Sum(x => x.Count) })
            .ToListAsync(cancellationToken);

        int TotalOf(ActivityEventType type) =>
            totals.Where(x => x.EventType == type).Sum(x => x.Count);

        var totalViews = TotalOf(ActivityEventType.ArticleViewed);
        var totalArticles = TotalOf(ActivityEventType.ArticleCreated);
        var totalComments = TotalOf(ActivityEventType.CommentCreated);

        var ratingTotals = await range
            .Where(e => e.EventType == ActivityEventType.ArticleRated)
            .GroupBy(e => e.RatingValue)
            .Select(g => new { RatingValue = g.Key, Count = g.Sum(x => x.Count) })
            .ToListAsync(cancellationToken);

        var totalThumbUp = ratingTotals
            .Where(x => x.RatingValue == RatingValue.ThumbUp).Sum(x => x.Count);
        var totalThumbDown = ratingTotals
            .Where(x => x.RatingValue == RatingValue.ThumbDown).Sum(x => x.Count);

        var viewCounts = await range
            .Where(e => e.EventType == ActivityEventType.ArticleViewed && e.ArticleId != null)
            .GroupBy(e => e.ArticleId!.Value)
            .Select(g => new { ArticleId = g.Key, Count = g.Sum(x => x.Count) })
            .OrderByDescending(x => x.Count)
            .Take(10)
            .ToListAsync(cancellationToken);

        var ratingCounts = await range
            .Where(e => e.EventType == ActivityEventType.ArticleRated && e.ArticleId != null)
            .GroupBy(e => e.ArticleId!.Value)
            .Select(g => new
            {
                ArticleId = g.Key,
                Up = g.Sum(x => x.RatingValue == RatingValue.ThumbUp ? x.Count : 0),
                Down = g.Sum(x => x.RatingValue == RatingValue.ThumbDown ? x.Count : 0)
            })
            .OrderByDescending(x => x.Up)
            .Take(10)
            .ToListAsync(cancellationToken);

        var articleIds = viewCounts.Select(x => x.ArticleId)
            .Concat(ratingCounts.Select(x => x.ArticleId))
            .Distinct()
            .ToList();

        var titles = await _db.Articles
            .AsNoTracking()
            .Where(a => articleIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Title })
            .ToDictionaryAsync(a => a.Id, a => a.Title, cancellationToken);

        string TitleOf(Guid id) => titles.TryGetValue(id, out var title) ? title : "(gelöscht)";

        var topViewed = viewCounts
            .Select(x => new ArticleActivity(x.ArticleId, TitleOf(x.ArticleId), x.Count))
            .ToList();

        var articleRatings = ratingCounts
            .Select(x => new ArticleRatingActivity(x.ArticleId, TitleOf(x.ArticleId), x.Up, x.Down))
            .ToList();

        var dailyRows = await range
            .GroupBy(e => e.CreatedAt.Date)
            .Select(g => new
            {
                Date = g.Key,
                Views = g.Where(x => x.EventType == ActivityEventType.ArticleViewed).Sum(x => x.Count),
                Comments = g.Where(x => x.EventType == ActivityEventType.CommentCreated).Sum(x => x.Count),
                Articles = g.Where(x => x.EventType == ActivityEventType.ArticleCreated).Sum(x => x.Count)
            })
            .OrderBy(x => x.Date)
            .ToListAsync(cancellationToken);

        var daily = dailyRows
            .Select(x => new DailyActivity(x.Date, x.Views, x.Comments, x.Articles))
            .ToList();

        var recent = await range
            .Include(e => e.Article)
            .Include(e => e.User)
            .OrderByDescending(e => e.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        return new ActivityOverview(
            totalViews, totalArticles, totalComments, totalThumbUp, totalThumbDown,
            topViewed, articleRatings, daily, recent);
    }

    public async Task<IReadOnlyList<ArticleViewHistory>> GetArticleViewHistoryAsync(
        DateTime fromUtc, DateTime toUtc, CancellationToken cancellationToken = default)
    {
        var range = _db.ActivityLogEntries
            .AsNoTracking()
            .Where(e => e.EventType == ActivityEventType.ArticleViewed
                        && e.ArticleId != null
                        && e.CreatedAt >= fromUtc && e.CreatedAt < toUtc);

        var grouped = await range
            .GroupBy(e => e.ArticleId!.Value)
            .Select(g => new
            {
                ArticleId = g.Key,
                PeriodViews = g.Sum(x => x.Count),
                LastViewedAt = (DateTime?)g.Max(x => x.CreatedAt)
            })
            .ToListAsync(cancellationToken);

        var ids = grouped.Select(g => g.ArticleId).ToList();
        var articles = await _db.Articles
            .AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new { a.Id, a.Title, a.ViewCount })
            .ToListAsync(cancellationToken);

        var dailyRows = await range
            .GroupBy(e => new { e.ArticleId, e.CreatedAt.Date })
            .Select(g => new
            {
                ArticleId = g.Key.ArticleId!.Value,
                Date = g.Key.Date,
                Views = g.Sum(x => x.Count)
            })
            .ToListAsync(cancellationToken);

        return articles
            .Select(a =>
            {
                var summary = grouped.First(g => g.ArticleId == a.Id);
                var daily = dailyRows
                    .Where(d => d.ArticleId == a.Id)
                    .OrderBy(d => d.Date)
                    .Select(d => new DailyViewCount(d.Date, d.Views))
                    .ToList();

                return new ArticleViewHistory(
                    a.Id,
                    a.Title,
                    a.ViewCount,
                    summary.PeriodViews,
                    summary.LastViewedAt,
                    daily);
            })
            .OrderByDescending(h => h.PeriodViews)
            .ThenByDescending(h => h.OverallViews)
            .ToList();
    }
}
