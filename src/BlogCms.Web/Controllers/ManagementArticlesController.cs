using BlogCms.Domain.Categories;
using BlogCms.Domain.Enums;
using BlogCms.Infrastructure.Categories;
using BlogCms.Infrastructure.Content;
using BlogCms.Web.Configuration;
using BlogCms.Web.Models.Api;
using BlogCms.Web.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace BlogCms.Web.Controllers;

/// <summary>
/// Management-API zur Pflege der Blog-Artikel: Anlegen, Bearbeiten, Löschen und
/// Lesen. Der Zugriff erfolgt über einen statischen API-Key
/// (Header <c>X-Api-Key</c>) und ist auf die Fernsteuerung durch Skripte und
/// KI-Clients ausgelegt. Die fachlichen Regeln des Beitrags-Workflows greifen
/// identisch zur Web-Oberfläche.
/// </summary>
/// <remarks>
/// <para><b>Ablauf-Tipps für automatisierte Clients:</b> Zuerst
/// <c>listArticles</c>/<c>getArticle</c> aufrufen, um IDs und Slugs zu finden;
/// Änderungen über <c>updateArticle</c> (Voll-Update) vornehmen;
/// <c>deleteArticle</c> führt einen Soft-Delete aus (der Artikel bleibt in der
/// Datenbank erhalten, verschwindet aber aus allen Auflistungen).</para>
/// <para><b>Fehlerbehandlung:</b> Alle Fehler antworten als
/// <c>application/problem+json</c>. Validierungsfehler (Status 400) enthalten
/// <c>errors[]</c> mit <c>field</c>/<c>message</c> und benennen die korrigierbaren
/// Felder direkt.</para>
/// </remarks>
[ApiController]
[Route("api/v1/articles")]
[Authorize(AuthenticationSchemes = ApiKeyDefaults.AuthenticationScheme)]
[EnableRateLimiting(ApiOptions.RateLimitPolicy)]
[Produces("application/json")]
public sealed class ManagementArticlesController : ControllerBase
{
    private const int DefaultPageSize = 20;
    private const int MaxPageSize = 50;

    private readonly IArticlePostingService _posting;
    private readonly IArticleService _articles;
    private readonly ICategoryService _categories;
    private readonly ApiOptions _apiOptions;
    private readonly ILogger<ManagementArticlesController> _logger;

    public ManagementArticlesController(
        IArticlePostingService posting,
        IArticleService articles,
        ICategoryService categories,
        IOptions<ApiOptions> apiOptions,
        ILogger<ManagementArticlesController> logger)
    {
        _posting = posting;
        _articles = articles;
        _categories = categories;
        _apiOptions = apiOptions.Value;
        _logger = logger;
    }

    /// <summary>
    /// Listet Artikel des Blogs inklusive Entwürfe und geplanter Beiträge,
    /// absteigend nach letzter Änderung sortiert.
    /// </summary>
    /// <param name="status">Optional: nur Artikel in diesem Status
    /// (<c>Draft</c>, <c>Scheduled</c>, <c>Published</c>, <c>Archived</c>).</param>
    /// <param name="query">Optional: Suchbegriff in Titel, Slug und Kurzbeschreibung.</param>
    /// <param name="page">Seitennummer (1-basiert, Standard 1).</param>
    /// <param name="pageSize">Elemente pro Seite (Standard 20, maximal 50).</param>
    /// <param name="cancellationToken">Bricht die Abfrage bei Client-Abbruch ab.</param>
    /// <response code="200">Paginierte Artikelliste.</response>
    /// <response code="401">Fehlender oder ungültiger API-Key.</response>
    /// <response code="429">Anfragen-Limit überschritten.</response>
    [HttpGet(Name = "listArticles")]
    [ProducesResponseType(typeof(PagedResponse<ArticleReadModel>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> ListArticles(
        [FromQuery] ArticleStatus? status = null,
        [FromQuery] string? query = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = DefaultPageSize,
        CancellationToken cancellationToken = default)
    {
        var currentPage = Math.Max(1, page);
        var currentPageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var (pageItems, total) = await _articles.GetForManagementAsync(
            authorId: null, statusFilter: status, search: query,
            page: currentPage, pageSize: currentPageSize, cancellationToken: cancellationToken);

        var items = pageItems
            .Select(ArticleReadModel.FromEntity)
            .ToList();

        return Ok(new PagedResponse<ArticleReadModel>(items, total, currentPage, currentPageSize));
    }

    /// <summary>
    /// Liest einen einzelnen Artikel inklusive Markdown-Quelltext, Tags, Hashtags
    /// und Medien-IDs.
    /// </summary>
    /// <param name="id">UUID des Artikels.</param>
    /// <param name="cancellationToken">Bricht die Abfrage bei Client-Abbruch ab.</param>
    /// <response code="200">Der vollständige Artikel.</response>
    /// <response code="401">Fehlender oder ungültiger API-Key.</response>
    /// <response code="404">Kein Artikel mit dieser ID.</response>
    [HttpGet("{id:guid}", Name = "getArticle")]
    [ProducesResponseType(typeof(ArticleReadModel), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetArticle(Guid id, CancellationToken cancellationToken)
    {
        var article = await _articles.GetByIdAsync(id, cancellationToken);
        if (article is null)
        {
            return NotFound(ApiProblems.NotFound($"Der Artikel {id} wurde nicht gefunden."));
        }

        return Ok(ArticleReadModel.FromEntity(article));
    }

    /// <summary>
    /// Legt einen neuen Artikel an. Der Artikel wird dem konfigurierten API-Benutzer
    /// (<c>Api:AuthorId</c>) als Autor zugeordnet. Der Antwort-Body enthält den
    /// gespeicherten Artikel inklusive vergebener <c>id</c> und <c>slug</c>.
    /// </summary>
    /// <remarks>
    /// Für <c>status = Published</c> oder <c>Scheduled</c> sind <c>excerpt</c>,
    /// <c>contentMarkdown</c> und eine Titelbild-Quelle Pflicht. Bei
    /// <c>status = Scheduled</c> muss <c>scheduledAt</c> in der Zukunft liegen.
    /// </remarks>
    /// <param name="model">Artikeldaten (Titel, Inhalt, Status, Metadaten).</param>
    /// <param name="cancellationToken">Bricht die Verarbeitung bei Client-Abbruch ab.</param>
    /// <response code="201">Artikel wurde angelegt; <c>Location</c> zeigt auf <c>getArticle</c>.</response>
    /// <response code="400">Validierungsfehler — Details in <c>errors[]</c>.</response>
    /// <response code="401">Fehlender oder ungültiger API-Key.</response>
    /// <response code="503"><c>Api:AuthorId</c> ist nicht konfiguriert.</response>
    [HttpPost(Name = "createArticle")]
    [ProducesResponseType(typeof(ArticleReadModel), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CreateArticle(
        [FromBody] ArticleWriteModel model, CancellationToken cancellationToken)
    {
        if (_apiOptions.AuthorId is not { } authorId)
        {
            _logger.LogWarning("API-Artikelanlage abgelehnt: Api:AuthorId ist nicht konfiguriert.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, ApiProblems.NotConfigured(
                "Für das Anlegen von Artikeln muss Api:AuthorId auf einen bestehenden " +
                "Benutzer mit Rolle Author oder Admin gesetzt sein."));
        }

        var categoryId = await ResolveCategoryIdAsync(model.Category, cancellationToken);
        if (categoryId is null)
        {
            return BadRequest(ApiProblems.Validation(
                [new ApiFieldError("category", "Die angegebene Kategorie existiert nicht.")]));
        }

        var result = await _posting.CreateAsync(
            ToPostRequest(model, categoryId.Value), authorId,
            clientIp: HttpContext.Connection.RemoteIpAddress?.ToString(),
            cancellationToken);

        if (!result.Succeeded)
        {
            return BadRequest(ApiProblems.Validation(
                result.Errors.Select(e => new ApiFieldError(e.Field, e.Message))));
        }

        var readModel = ArticleReadModel.FromEntity(result.Article!);
        _logger.LogInformation("API: Artikel {ArticleId} angelegt ({Status}).", readModel.Id, readModel.Status);
        return CreatedAtAction(nameof(GetArticle), new { id = readModel.Id }, readModel);
    }

    /// <summary>
    /// Bearbeitet einen bestehenden Artikel vollständig (Voll-Update). Alle Felder
    /// werden aus dem Request übernommen; nicht gesendete Listenfelder werden geleert.
    /// Auch Statuswechsel (Veröffentlichen, Planen, Zurückziehen, Archivieren)
    /// erfolgen über diesen Endpunkt.
    /// </summary>
    /// <param name="id">UUID des zu bearbeitenden Artikels.</param>
    /// <param name="model">Vollständige Artikeldaten — Voll-Update aller Felder.</param>
    /// <param name="cancellationToken">Bricht die Verarbeitung bei Client-Abbruch ab.</param>
    /// <response code="200">Der aktualisierte Artikel.</response>
    /// <response code="400">Validierungsfehler — Details in <c>errors[]</c>.</response>
    /// <response code="401">Fehlender oder ungültiger API-Key.</response>
    /// <response code="404">Kein Artikel mit dieser ID.</response>
    [HttpPut("{id:guid}", Name = "updateArticle")]
    [ProducesResponseType(typeof(ArticleReadModel), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateArticle(
        Guid id, [FromBody] ArticleWriteModel model, CancellationToken cancellationToken)
    {
        var existing = await _articles.GetByIdAsync(id, cancellationToken);
        if (existing is null)
        {
            return NotFound(ApiProblems.NotFound($"Der Artikel {id} wurde nicht gefunden."));
        }

        // Die API handelt im Namen des konfigurierten API-Benutzers; ohne diesen
        // dient der ursprüngliche Autor als Akteur (Medienzuordnung).
        var actorId = _apiOptions.AuthorId ?? existing.AuthorId;

        var categoryId = await ResolveCategoryIdAsync(model.Category, cancellationToken);
        if (categoryId is null)
        {
            return BadRequest(ApiProblems.Validation(
                [new ApiFieldError("category", "Die angegebene Kategorie existiert nicht.")]));
        }

        var result = await _posting.UpdateAsync(
            id, ToPostRequest(model, categoryId.Value), actorId, cancellationToken);
        if (!result.Succeeded)
        {
            return BadRequest(ApiProblems.Validation(
                result.Errors.Select(e => new ApiFieldError(e.Field, e.Message))));
        }

        var readModel = ArticleReadModel.FromEntity(result.Article!);
        _logger.LogInformation("API: Artikel {ArticleId} bearbeitet ({Status}).", readModel.Id, readModel.Status);
        return Ok(readModel);
    }

    /// <summary>
    /// Löscht einen Artikel (Soft-Delete: der Artikel bleibt in der Datenbank
    /// erhalten, ist aber öffentlich und in der Verwaltung nicht mehr sichtbar).
    /// </summary>
    /// <param name="id">UUID des zu löschenden Artikels.</param>
    /// <param name="cancellationToken">Bricht die Verarbeitung bei Client-Abbruch ab.</param>
    /// <response code="204">Artikel wurde gelöscht.</response>
    /// <response code="401">Fehlender oder ungültiger API-Key.</response>
    /// <response code="404">Kein Artikel mit dieser ID.</response>
    [HttpDelete("{id:guid}", Name = "deleteArticle")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteArticle(Guid id, CancellationToken cancellationToken)
    {
        var existing = await _articles.GetByIdAsync(id, cancellationToken);
        if (existing is null)
        {
            return NotFound(ApiProblems.NotFound($"Der Artikel {id} wurde nicht gefunden."));
        }

        await _articles.SoftDeleteAsync(id, cancellationToken);
        _logger.LogInformation("API: Artikel {ArticleId} gelöscht (Soft-Delete).", id);
        return NoContent();
    }

    /// <summary>
    /// Ersetzt die Hashtags eines Artikels vollständig, ohne andere Felder
    /// anzufassen. Eine leere Liste entfernt alle Hashtags. Unbekannte Hashtags
    /// werden angelegt.
    /// </summary>
    /// <param name="id">UUID des Artikels.</param>
    /// <param name="model">Die neuen Hashtags (ohne führendes <c>#</c>).</param>
    /// <param name="cancellationToken">Bricht die Verarbeitung bei Client-Abbruch ab.</param>
    /// <response code="200">Der aktualisierte Artikel inklusive neuer Hashtags.</response>
    /// <response code="401">Fehlender oder ungültiger API-Key.</response>
    /// <response code="404">Kein Artikel mit dieser ID.</response>
    [HttpPut("{id:guid}/hashtags", Name = "setArticleHashtags")]
    [ProducesResponseType(typeof(ArticleReadModel), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SetArticleHashtags(
        Guid id, [FromBody] HashtagUpdateModel model, CancellationToken cancellationToken)
    {
        var updated = await _articles.SetHashtagsAsync(
            id, model.Hashtags ?? [], cancellationToken);
        if (updated is null)
        {
            return NotFound(ApiProblems.NotFound($"Der Artikel {id} wurde nicht gefunden."));
        }

        _logger.LogInformation(
            "API: Hashtags von Artikel {ArticleId} ersetzt ({Count}).",
            id, updated.ArticleHashtags.Count);
        return Ok(ArticleReadModel.FromEntity(updated));
    }

    /// <summary>
    /// Entfernt alle Hashtags eines Artikels. Andere Felder bleiben unverändert.
    /// </summary>
    /// <param name="id">UUID des Artikels.</param>
    /// <param name="cancellationToken">Bricht die Verarbeitung bei Client-Abbruch ab.</param>
    /// <response code="204">Hashtags wurden entfernt.</response>
    /// <response code="401">Fehlender oder ungültiger API-Key.</response>
    /// <response code="404">Kein Artikel mit dieser ID.</response>
    [HttpDelete("{id:guid}/hashtags", Name = "clearArticleHashtags")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ClearArticleHashtags(
        Guid id, CancellationToken cancellationToken)
    {
        var updated = await _articles.SetHashtagsAsync(id, [], cancellationToken);
        if (updated is null)
        {
            return NotFound(ApiProblems.NotFound($"Der Artikel {id} wurde nicht gefunden."));
        }

        _logger.LogInformation("API: Hashtags von Artikel {ArticleId} entfernt.", id);
        return NoContent();
    }

    /// <summary>
    /// Bildet das API-Schreibmodell auf den präsentationsunabhängigen
    /// Schreib-Request der Anwendungsschicht ab. Datei-Uploads sind der API
    /// bewusst nicht Teil des JSON-Workflows — Titelbilder erfolgen über
    /// <c>titleImageUrl</c> oder <c>uploadedImageIds</c>.
    /// </summary>
    private async Task<Guid?> ResolveCategoryIdAsync(
        string? category, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            // Guid.Empty is the sentinel that ArticlePostingService maps to undefined.
            return Guid.Empty;
        }

        var bySlug = await _categories.GetBySlugAsync(category, cancellationToken);
        if (bySlug is not null)
        {
            return bySlug.Id;
        }

        // Tolerate the legacy enum names and the human-readable display names.
        var all = await _categories.GetAllAsync(cancellationToken);
        var trimmed = category.Trim();
        var byName = all.FirstOrDefault(c =>
            string.Equals(c.Name, trimmed, StringComparison.OrdinalIgnoreCase));
        if (byName is not null)
        {
            return byName.Id;
        }

        if (Guid.TryParse(trimmed, out var byId) && all.Any(c => c.Id == byId))
        {
            return byId;
        }

        return null;
    }

    private static ArticlePostRequest ToPostRequest(ArticleWriteModel model, Guid categoryId)
    {
        // Merge the plural field with the legacy single URL, preserving order and
        // dropping duplicates. Invalid entries are filtered by ParseVideoUrls.
        var videoUrls = (model.VideoUrls ?? [])
            .Concat(string.IsNullOrWhiteSpace(model.VideoUrl) ? [] : new[] { model.VideoUrl })
            .ToList();

        return new ArticlePostRequest(
            Title: model.Title ?? string.Empty,
            Slug: model.Slug,
            TitleImageUrl: model.TitleImageUrl,
            Excerpt: model.Excerpt ?? string.Empty,
            ContentMarkdown: model.ContentMarkdown ?? string.Empty,
            CategoryId: categoryId,
            AccessLevel: model.AccessLevel,
            Origin: model.Origin,
            Status: model.Status,
            ScheduledAt: model.ScheduledAt,
            Tags: model.Tags ?? [],
            Hashtags: model.Hashtags ?? [],
            VideoUrls: ArticlePostRequest.ParseVideoUrls(string.Join('\n', videoUrls)),
            CoverUpload: null,
            ContentUploads: [],
            UploadedImageIds: model.UploadedImageIds ?? []);
    }
}
