using BlogCms.Domain.Entities;
using BlogCms.Domain.Enums;
using BlogCms.Infrastructure.Categories;
using BlogCms.Infrastructure.Content;
using BlogCms.Infrastructure.Media;
using BlogCms.Web.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace BlogCms.Web.Pages.Admin.Articles;

[Authorize(Policy = Policies.RequireAuthor)]
public class IndexModel : PageModel
{
    private readonly IArticleService _articles;
    private readonly IMediaService _media;
    private readonly ICategoryService _categories;
    private readonly UserManager<User> _userManager;

    public IndexModel(
        IArticleService articles,
        IMediaService media,
        ICategoryService categories,
        UserManager<User> userManager)
    {
        _articles = articles;
        _media = media;
        _categories = categories;
        _userManager = userManager;
    }

    private const int PageSize = 20;

    public IReadOnlyList<Article> Articles { get; private set; } = [];

    public IReadOnlyList<Category> Categories { get; private set; } = [];

    public int TotalCount { get; private set; }

    public int CurrentPage { get; private set; } = 1;

    public int TotalPages => TotalCount == 0 ? 1 : (int)Math.Ceiling(TotalCount / (double)PageSize);

    [BindProperty(SupportsGet = true)]
    public string? Filter { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Search { get; set; }

    [BindProperty(SupportsGet = true)]
    public int Page { get; set; } = 1;

    public bool IsAdmin => User.IsInRole(nameof(UserRole.Admin));

    private Guid CurrentUserId =>
        Guid.TryParse(_userManager.GetUserId(User), out var id) ? id : Guid.Empty;

    public string? TitleImageUrl(Article article) => BlogCms.Web.Content.ArticleDisplay.ResolveTitleImage(article, _media);

    public async Task OnGetAsync()
    {
        ArticleStatus? statusFilter = Enum.TryParse<ArticleStatus>(Filter, ignoreCase: true, out var parsed)
            ? parsed
            : null;

        CurrentPage = Math.Max(1, Page);

        Guid? authorFilter = IsAdmin ? null : CurrentUserId;
        var (items, total) = await _articles.GetForManagementAsync(
            authorFilter, statusFilter, Search, CurrentPage, PageSize);

        Articles = items;
        TotalCount = total;
        Categories = await _categories.GetAllAsync();
    }

    public async Task<IActionResult> OnPostChangeCategoryAsync(Guid id, Guid categoryId)
    {
        if (!IsAdmin)
        {
            return Forbid();
        }

        var result = await _categories.AssignArticleAsync(id, categoryId);
        TempData[result.Succeeded ? "Message" : "Error"] = result.Succeeded
            ? "Die Kategorie des Beitrags wurde geändert."
            : result.Error;

        return RedirectToPage(new { Filter, Search });
    }

    public async Task<IActionResult> OnPostChangeStatusAsync(Guid id, ArticleStatus targetStatus)
    {
        var article = await _articles.GetByIdAsync(id);
        if (article is null)
        {
            return RedirectToPage(new { Filter, Search });
        }

        if (!IsAdmin && article.AuthorId != CurrentUserId)
        {
            return Forbid();
        }

        if (targetStatus == ArticleStatus.Published)
        {
            var hasCover = !string.IsNullOrWhiteSpace(article.TitleImageUrl) || article.MediaAssets.Count > 0;
            if (!hasCover || string.IsNullOrWhiteSpace(article.Excerpt) || string.IsNullOrWhiteSpace(article.ContentMarkdown))
            {
                TempData["Error"] = "Zum Veröffentlichen müssen Titelbild, Kurzbeschreibung und Inhalt vorhanden sein.";
                return RedirectToPage(new { Filter, Search });
            }
        }

        article.Status = targetStatus;
        await _articles.UpdateAsync(
            article,
            article.ArticleTags.Select(at => at.Tag!.Name),
            article.ArticleHashtags.Select(ah => ah.Hashtag!.Name));

        TempData["Message"] = $"Status für „{article.Title}“ auf {BlogCms.Web.Content.ArticleDisplay.StatusLabel(targetStatus)} geändert.";
        return RedirectToPage(new { Filter, Search });
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id)
    {
        var article = await _articles.GetByIdAsync(id);
        if (article is null)
        {
            return RedirectToPage();
        }

        // Ownership check server-side: authors may only delete their own articles.
        if (!IsAdmin && article.AuthorId != (Guid.TryParse(_userManager.GetUserId(User), out var uid) ? uid : Guid.Empty))
        {
            return Forbid();
        }

        await _articles.SoftDeleteAsync(id);
        return RedirectToPage();
    }
}
