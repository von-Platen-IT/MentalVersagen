using BlogCms.Domain.Entities;
using Microsoft.Extensions.Caching.Memory;

namespace BlogCms.Infrastructure.Content;

/// <summary>
/// Caches the rendered, sanitized HTML of an article. Rendering Markdown is
/// comparatively expensive, so the result is reused until the article changes.
/// </summary>
public interface IArticleHtmlCache
{
    /// <summary>
    /// Returns the cached HTML for the article, rendering it on first use.
    /// The cache key includes <see cref="EntityBase.UpdatedAt"/>, so an edited
    /// article automatically gets a fresh entry.
    /// </summary>
    string GetOrRender(Article article);
}

/// <summary>
/// Process-local implementation backed by <see cref="IMemoryCache"/>.
/// With multiple application instances each instance renders once; that is
/// acceptable because the cache is only a performance optimisation.
/// </summary>
public sealed class ArticleHtmlCache : IArticleHtmlCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    private readonly IMemoryCache _cache;
    private readonly IMarkdownRenderer _renderer;

    public ArticleHtmlCache(IMemoryCache cache, IMarkdownRenderer renderer)
    {
        _cache = cache;
        _renderer = renderer;
    }

    public string GetOrRender(Article article)
    {
        var key = $"article-html:{article.Id}:{article.UpdatedAt.Ticks}";

        return _cache.GetOrCreate(key, entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = Lifetime;
            entry.Size = 1;
            return _renderer.ToSafeHtml(article.ContentMarkdown);
        }) ?? string.Empty;
    }
}
