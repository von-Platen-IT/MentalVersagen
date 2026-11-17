using BlogCms.Domain.Entities;
using BlogCms.Infrastructure.Content;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace BlogCms.Tests;

public class ArticleHtmlCacheTests
{
    private sealed class CountingRenderer : IMarkdownRenderer
    {
        public int Calls { get; private set; }

        public string ToSafeHtml(string? markdown)
        {
            Calls++;
            return $"<p>{markdown}</p>";
        }
    }

    private static Article NewArticle(string markdown) => new()
    {
        Title = "Titel",
        ContentMarkdown = markdown,
        UpdatedAt = DateTime.UtcNow
    };

    [Fact]
    public void GetOrRender_RendersOnlyOnceForSameVersion()
    {
        var renderer = new CountingRenderer();
        var cache = new ArticleHtmlCache(new MemoryCache(new MemoryCacheOptions()), renderer);
        var article = NewArticle("Hallo");

        var first = cache.GetOrRender(article);
        var second = cache.GetOrRender(article);

        Assert.Equal(first, second);
        Assert.Equal(1, renderer.Calls);
    }

    [Fact]
    public void GetOrRender_RerendersAfterArticleChanged()
    {
        var renderer = new CountingRenderer();
        var cache = new ArticleHtmlCache(new MemoryCache(new MemoryCacheOptions()), renderer);
        var article = NewArticle("Alt");

        var first = cache.GetOrRender(article);

        article.ContentMarkdown = "Neu";
        article.UpdatedAt = article.UpdatedAt.AddSeconds(1);

        var second = cache.GetOrRender(article);

        Assert.Contains("Alt", first);
        Assert.Contains("Neu", second);
        Assert.Equal(2, renderer.Calls);
    }
}
