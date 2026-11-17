using BlogCms.Domain.Categories;
using BlogCms.Domain.Entities;
using BlogCms.Domain.Enums;
using BlogCms.Infrastructure.Activity;
using BlogCms.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace BlogCms.Tests;

public class ViewCounterTests
{
    private static Article NewArticle(string title) => new()
    {
        Title = title,
        ContentMarkdown = "Inhalt",
        CategoryId = CategoryIds.Politik,
        Status = ArticleStatus.Published,
        PublishedAt = DateTime.UtcNow,
        AuthorId = Guid.NewGuid()
    };

    [Fact]
    public void Add_AccumulatesAndDrainClearsBuffer()
    {
        var counter = new ViewCounter();
        var articleId = Guid.NewGuid();

        counter.Add(articleId);
        counter.Add(articleId);
        counter.Add(articleId);

        var drained = counter.Drain();

        Assert.Equal(3, drained[articleId]);
        Assert.Empty(counter.Drain());
    }

    [Fact]
    public void AddDelta_Accumulates()
    {
        var counter = new ViewCounter();
        var articleId = Guid.NewGuid();

        counter.Add(articleId, 4);
        counter.Add(articleId, 6);

        Assert.Equal(10, counter.Drain()[articleId]);
    }

    [Fact]
    public async Task Flush_WritesSummedCountAndIncrementsViewCount()
    {
        var db = TestDb.Create();
        var article = NewArticle("A");
        db.Articles.Add(article);
        await db.SaveChangesAsync();

        var counter = new ViewCounter();
        counter.Add(article.Id);
        counter.Add(article.Id);
        counter.Add(article.Id);

        var service = BuildFlushService(db, counter);
        await service.FlushAsync();

        var stored = await db.Articles.SingleAsync(a => a.Id == article.Id);
        Assert.Equal(3, stored.ViewCount);

        var entry = await db.ActivityLogEntries.SingleAsync();
        Assert.Equal(ActivityEventType.ArticleViewed, entry.EventType);
        Assert.Equal(article.Id, entry.ArticleId);
        Assert.Equal(3, entry.Count);
    }

    [Fact]
    public async Task Flush_EmptyBuffer_DoesNothing()
    {
        var db = TestDb.Create();
        var service = BuildFlushService(db, new ViewCounter());

        await service.FlushAsync();

        Assert.Empty(await db.ActivityLogEntries.ToListAsync());
    }

    private static ViewCountFlushService BuildFlushService(AppDbContext db, IViewCounter counter)
    {
        var services = new ServiceCollection();
        services.AddSingleton(db);
        var provider = services.BuildServiceProvider();

        var configuration = new ConfigurationBuilder().Build();

        return new ViewCountFlushService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            counter,
            configuration,
            NullLogger<ViewCountFlushService>.Instance);
    }
}
