using System.IO.Compression;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using BlogCms.Domain.Entities;
using BlogCms.Domain.Enums;
using BlogCms.Infrastructure.Activity;
using BlogCms.Infrastructure.Captcha;
using BlogCms.Infrastructure.Categories;
using BlogCms.Infrastructure.Comments;
using BlogCms.Infrastructure.Contact;
using BlogCms.Infrastructure.Content;
using BlogCms.Infrastructure.Data;
using BlogCms.Infrastructure.Email;
using BlogCms.Infrastructure.LinkLists;
using BlogCms.Infrastructure.Media;
using BlogCms.Infrastructure.Membership;
using BlogCms.Infrastructure.Newsletter;
using BlogCms.Infrastructure.Payments;
using BlogCms.Infrastructure.Ratings;
using BlogCms.Infrastructure.Settings;
using BlogCms.Web.Authorization;
using BlogCms.Web.Configuration;
using BlogCms.Web.Models.Api;
using BlogCms.Web.Security;
using BlogCms.Web.Seo;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

// Load local .env (KEY=VALUE) into process environment variables BEFORE the
// configuration is built, so flags like Features__MonetizationEnabled are picked
// up. Real environment variables (e.g. from Docker) keep precedence.
EnvFileLoader.Load();

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddRazorPages();
builder.Services.AddControllers().AddJsonOptions(options =>
{
    // Enums als Klartextwerte (z. B. "Published") — konsistent zur Persistenz und
    // gut lesbar für automatisierte API-Clients.
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
});
// Bounded in-memory cache: every entry sets Size = 1, so the limit caps the
// number of cached items (article HTML, oEmbed results, throttle counters).
builder.Services.AddMemoryCache(options =>
{
    options.SizeLimit = 10_000;
});

// Response compression (Brotli/Gzip) for HTML, JSON, CSS, JS and SVG.
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
        ["application/json", "image/svg+xml"]);
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});
builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

// Management-API: statischer API-Key, Autorzuordnung, Swagger-UI-Sichtbarkeit und
// Anfragen-Drosselung (siehe plans/api-artikelverwaltung.md).
builder.Services.Configure<ApiOptions>(
    builder.Configuration.GetSection(ApiOptions.SectionName));

// Feature flags: steuern die UI-Sichtbarkeit von Monetarisierung und Login
// (Sektion "Features" bzw. z. B. Features__MonetizationEnabled / Features__LoginEnabled).
builder.Services.Configure<FeatureOptions>(
    builder.Configuration.GetSection(FeatureOptions.SectionName));

// Öffentliche Adresse der Anwendung: Basis aller absoluten URLs, die nach außen
// gehen (RSS-Feed, Bestätigungs-/Abmelde-Links in E-Mails). Hinter einem
// Reverse-Proxy liefert der Request sonst nur den internen Host — entweder
// über Site__PublicBaseUrl (fest) oder über X-Forwarded-Proto/Host.
builder.Services.Configure<SiteOptions>(
    builder.Configuration.GetSection(SiteOptions.SectionName));

// SEO: Sitemap-Erzeugung und Zugriff auf den HttpContext fuer die URLs.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<SitemapBuilder>();

// Database: PostgreSQL via EF Core. The connection string is supplied through
// configuration (appsettings.Development.json, environment variables such as
// ConnectionStrings__DefaultConnection, or user secrets) — never hardcoded.
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "Connection string 'DefaultConnection' not found. Set it via appsettings.Development.json, " +
        "the ConnectionStrings__DefaultConnection environment variable, or user secrets.");

builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

// Identity: custom User (Guid) + role store backed by the same AppDbContext.
builder.Services
    .AddIdentity<User, IdentityRole<Guid>>(options =>
    {
        // E-mail confirmation is mandatory before commenting / subscribing.
        options.SignIn.RequireConfirmedEmail = true;
        options.User.RequireUniqueEmail = true;

        options.Password.RequiredLength = 10;
        options.Password.RequireNonAlphanumeric = false;

        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

// Anmelde-Cookie absichern: HttpOnly, SameSite=Lax und (in Produktion) Secure.
// In der Entwicklung ist Secure standardmäßig aus, damit HTTP lokal funktioniert;
// über Site__CookieSecure lässt sich das explizit steuern.
var cookieSecure = builder.Configuration.GetValue<bool?>("Site:CookieSecure")
    ?? !builder.Environment.IsDevelopment();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.SlidingExpiration = true;
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecure
        ? CookieSecurePolicy.Always
        : CookieSecurePolicy.SameAsRequest;
});

// Management-API: eigener API-Key-Authentifizierungsweg neben der Cookie-Auth der
// Razor Pages. Die Controller fordern das Schema explizit an
// ([Authorize(AuthenticationSchemes = "ApiKey")]) — die Cookie-Auth bleibt unberührt.
builder.Services
    .AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(
        ApiKeyDefaults.AuthenticationScheme, _ => { });

// ProblemDetails (RFC 7807) für die Fehlerausgabe der Management-API.
builder.Services.AddProblemDetails();

// OpenAPI-Dokumentation der Management-API: Spec-Generierung inkl. ApiKey-Schema,
// XML-Kommentaren und KI-Kurzleitfaden (siehe SwaggerSetup).
builder.Services.AddSwaggerGen(SwaggerSetup.ConfigureGen);

// Auch automatische Model-Binding-Fehler antworten im einheitlichen API-Format
// (ProblemDetails mit errors[] aus field/message).
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var errors = context.ModelState
            .Where(entry => entry.Value?.Errors.Count > 0)
            .SelectMany(entry => entry.Value!.Errors
                .Select(error => new ApiFieldError(
                    entry.Key,
                    string.IsNullOrWhiteSpace(error.ErrorMessage)
                        ? "Ungültiger Wert."
                        : error.ErrorMessage)));
        return new BadRequestObjectResult(ApiProblems.Validation(errors));
    };
});

// Email: der Versand ist konfigurierbar. Ohne Zugangsdaten bleibt der
// Dev-Fallback aktiv (schreibt .html-Dateien), damit die App ohne Credentials
// startet — Tests, CI und der frische Dev-Container brauchen keine Mail.
// Siehe docs/04-mailversand.md.
builder.Services.Configure<EmailOptions>(
    builder.Configuration.GetSection(EmailOptions.SectionName));
builder.Services.AddScoped<IAppEmailSender>(serviceProvider =>
{
    var emailOptions = serviceProvider.GetRequiredService<IOptions<EmailOptions>>().Value;
    return emailOptions.IsConfigured
        ? ActivatorUtilities.CreateInstance<SmtpEmailSender>(serviceProvider)
        : ActivatorUtilities.CreateInstance<DevEmailSender>(serviceProvider);
});

// Content: Markdown rendering (sanitized), slug generation and article logic.
builder.Services.AddSingleton<IMarkdownRenderer, MarkdownRenderer>();
builder.Services.AddSingleton<IArticleHtmlCache, ArticleHtmlCache>();
builder.Services.AddSingleton<ISlugGenerator, SlugGenerator>();
builder.Services.AddScoped<ICategoryService, CategoryService>();
builder.Services.AddScoped<ISettingsService, SettingsService>();
builder.Services.AddScoped<IArticleService, ArticleService>();
builder.Services.AddScoped<IArticlePostingService, ArticlePostingService>();

// Scheduled publication: background poller that flips due "Scheduled" articles (BR-032).
builder.Services.AddHostedService<ArticleSchedulerService>();

// Ratings: thumbs up/down for articles and comments (BR-070/BR-071/BR-072).
builder.Services.AddScoped<IRatingService, RatingService>();

// Link lists: admin-curated, ordered article lists (BR-090/BR-091/BR-092).
builder.Services.AddScoped<ILinkListService, LinkListService>();

// Activity log: unified recording of views, article/comment creation and ratings.
builder.Services.AddScoped<IActivityLogService, ActivityLogService>();

// View counts are buffered in memory and flushed periodically so a page view
// does not trigger a write query during traffic spikes.
builder.Services.AddSingleton<IViewCounter, ViewCounter>();
builder.Services.AddHostedService<ViewCountFlushService>();

// Comments: moderation mode, blocklist filter and rate limiting are configurable.
builder.Services.Configure<CommentOptions>(
    builder.Configuration.GetSection(CommentOptions.SectionName));
builder.Services.AddScoped<ICommentService, CommentService>();

// Media: storage abstraction (Local dev / S3-compatible), image processing and oEmbed.
builder.Services.Configure<MediaOptions>(options =>
{
    builder.Configuration.GetSection(MediaOptions.SectionName).Bind(options);

    // Local dev storage defaults to wwwroot/uploads so files are served statically.
    if (string.IsNullOrWhiteSpace(options.LocalRootPath))
    {
        options.LocalRootPath = Path.Combine(builder.Environment.WebRootPath ?? "wwwroot", "uploads");
    }
});

builder.Services.AddSingleton<IImageProcessor, MagickImageProcessor>();
builder.Services.AddScoped<IMediaService, MediaService>();
builder.Services.AddSingleton<IOEmbedService, OEmbedService>();
builder.Services.AddHttpClient("oembed", client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("BlogCms/1.0");
});

// Storage backend is chosen by configuration; Local is the credential-free default.
builder.Services.AddSingleton<IStorageService>(serviceProvider =>
{
    var mediaOptions = serviceProvider.GetRequiredService<IOptions<MediaOptions>>().Value;
    return string.Equals(mediaOptions.Provider, "S3", StringComparison.OrdinalIgnoreCase)
        ? ActivatorUtilities.CreateInstance<S3StorageService>(serviceProvider)
        : ActivatorUtilities.CreateInstance<LocalDiskStorageService>(serviceProvider);
});

// Membership: the single subscription source of truth. Disabled by default;
// when disabled, Public is free, Registered requires login and Premium is
// admin-only (the practical behaviour before any subscribers existed).
builder.Services.Configure<MembershipOptions>(
    builder.Configuration.GetSection(MembershipOptions.SectionName));
builder.Services.AddScoped<IMembershipService, MembershipService>();
builder.Services.AddScoped<IMembershipWebhookHandler, MembershipWebhookHandler>();
builder.Services.AddScoped<IMembershipSyncService, MembershipSyncService>();
builder.Services.AddHostedService<MembershipSyncBackgroundService>();
builder.Services.AddScoped<IStripeMembershipService>(serviceProvider =>
{
    var membershipOptions =
        serviceProvider.GetRequiredService<IOptions<MembershipOptions>>().Value;

    // Without a secret key the dev fake keeps checkout/webhook runnable locally.
    return string.IsNullOrWhiteSpace(membershipOptions.SecretKey)
        ? ActivatorUtilities.CreateInstance<FakeStripeMembershipService>(serviceProvider)
        : ActivatorUtilities.CreateInstance<StripeMembershipService>(serviceProvider);
});

// Donations: one-time donations remain independent from memberships.
builder.Services.AddScoped<IDonationService, DonationService>();

// Newsletter: double opt-in with token-based unsubscribe and cleanup job.
builder.Services.Configure<NewsletterOptions>(
    builder.Configuration.GetSection(NewsletterOptions.SectionName));
builder.Services.AddScoped<INewsletterService, NewsletterService>();
builder.Services.AddHostedService<NewsletterCleanupService>();

// Authorization: role-based moderation/admin. Premium access is decided by the
// membership service during article rendering, not by a separate policy.
builder.Services.AddAuthorization(options =>
{
    // Authors manage their own articles; admins manage everything (FeatureFix1 BR-013/BR-014).
    options.AddPolicy(Policies.RequireAuthor,
        policy => policy.RequireRole(nameof(UserRole.Author), nameof(UserRole.Admin)));
    options.AddPolicy(Policies.RequireModerator,
        policy => policy.RequireRole(nameof(UserRole.Moderator), nameof(UserRole.Admin)));
    options.AddPolicy(Policies.RequireAdmin,
        policy => policy.RequireRole(nameof(UserRole.Admin)));
    // Registered access: any authenticated user (FeatureFix1 BR-110).
    options.AddPolicy(Policies.RegisteredAccess,
        policy => policy.RequireAuthenticatedUser());
});

// Captcha für die Registrierung: Aufgabe + signierter Token (Data Protection).
builder.Services.Configure<CaptchaOptions>(builder.Configuration.GetSection(CaptchaOptions.SectionName));
builder.Services.AddScoped<ICaptchaService, DataProtectionCaptchaService>();

// Drosselung gegen Massenregistrierungen: zählt nur die tatsächlichen
// Registrierungsversuche (POST) pro IP-Adresse — nicht die Seitenaufrufe.
builder.Services.AddSingleton<IRegistrationThrottle, MemoryCacheRegistrationThrottle>();

// Kontaktformular: Zieladresse und Drosselung sind konfigurierbar. Die
// Drosselung zählt nur tatsächliche Sendeversuche pro IP-Adresse.
builder.Services.Configure<ContactOptions>(
    builder.Configuration.GetSection(ContactOptions.SectionName));
builder.Services.AddSingleton<IContactThrottle, MemoryCacheContactThrottle>();

// Newsletter sign-up: captcha + honeypot + IP throttle (see Subscribe page).
builder.Services.AddSingleton<INewsletterThrottle, MemoryCacheNewsletterThrottle>();

// Drosselung der Passwort-Reset-Anfragen: verhindert Mail-Flooding und das
// schnelle Durchprobieren von E-Mail-Adressen über das Formular.
builder.Services.AddSingleton<IPasswordResetThrottle, MemoryCachePasswordResetThrottle>();

// Drosselung der Management-API: Fixed-Window pro Client-IP (Standard 60/min).
var apiRateLimitPerMinute = Math.Max(
    1, builder.Configuration.GetValue<int?>("Api:RateLimitPerMinute") ?? 60);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(ApiOptions.RateLimitPolicy, httpContext =>
    {
        var partitionKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(partitionKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = apiRateLimitPerMinute,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
    options.OnRejected = async (context, cancellationToken) =>
    {
        if (context.HttpContext.Request.Path.StartsWithSegments("/api"))
        {
            await ApiProblems.WriteAsync(
                context.HttpContext.Response, ApiProblems.RateLimitExceeded(), cancellationToken);
        }
    };
});

var app = builder.Build();

// Welcher Mailversand tatsächlich aktiv ist, gehört ins Log: nur der Providername
// und das IsConfigured-Flag, niemals Host mit Zugangsdaten.
{
    var mailOptions = app.Services.GetRequiredService<IOptions<EmailOptions>>().Value;

    app.Logger.LogInformation(
        "E-Mail-Versand aktiv: {Provider} (konfiguriert: {Configured})",
        mailOptions.Provider,
        mailOptions.IsConfigured);

    if (!mailOptions.IsConfigured && !app.Environment.IsDevelopment())
    {
        // Auf Produktion ohne konfigurierten Versand landen keine E-Mails an.
        app.Logger.LogWarning(
            "E-Mail-Versand ist NICHT konfiguriert (Provider '{Provider}'). Registrierungs- " +
            "und Newsletter-Bestätigungen werden nicht zugestellt. Bitte Email__Provider, " +
            "Email__Host, Email__UserName, Email__Password und Email__FromAddress setzen.",
            mailOptions.Provider);
    }
}

// Management-API: Start-Hinweise. Die API ist ohne konfigurierten Key bewusst
// geschlossen (Fail-Closed); ein fehlender Autor blockiert nur das Anlegen.
var apiOptions = app.Services.GetRequiredService<IOptions<ApiOptions>>().Value;
if (!apiOptions.IsConfigured)
{
    app.Logger.LogWarning(
        "Management-API: kein Api:Key konfiguriert — /api/v1 bleibt für jeden Zugriff " +
        "geschlossen (Fail-Closed). Für die Nutzung Api__Key in .env setzen.");
}
else if (apiOptions.Key.Length < 32)
{
    app.Logger.LogWarning(
        "Management-API: der konfigurierte Api:Key ist kürzer als 32 Zeichen — bitte " +
        "einen längeren Zufallskey verwenden (z. B. openssl rand -hex 32).");
}

if (apiOptions.AuthorId is null)
{
    app.Logger.LogWarning(
        "Management-API: Api:AuthorId ist nicht konfiguriert — das Anlegen von Artikeln " +
        "über die API wird mit 503 abgelehnt.");
}

// Configure the HTTP request pipeline.
//
// Forwarded-Header zuerst: Hinter einem Reverse-Proxy (nginx, Traefik, Caddy)
// teilt der Proxy über X-Forwarded-Proto/Host mit, unter welcher öffentlichen
// Adresse die Anfrage eigentlich lief. Ohne diese Auswertung wäre Request.Host
// der interne Containername und Request.Scheme "http" — RSS-Feed und alle
// E-Mail-Links zeigten dann ins Leere.
var siteOptions = app.Services.GetRequiredService<IOptions<SiteOptions>>().Value;

if (siteOptions.HasOpenProxyTrust)
{
    app.Logger.LogWarning(
        "Site:KnownProxies ist leer, aber UseForwardedHeaders ist aktiv — es wird jedem Proxy " +
        "vertraut. Die IP-Drosseln sind damit umgehbar. Bitte Site__KnownProxies setzen.");
}

if (siteOptions.UseForwardedHeaders)
{
    var forwardedOptions = new ForwardedHeadersOptions
    {
        ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost
    };

    // Standardmäßig vertraut ASP.NET Core nur Loopback-Adressen. Im
    // Container-Netz ist der Proxy aber der Host-Gateway bzw. eine dynamische
    // IP — daher werden die Listen geleert, sofern nicht ausdrücklich
    // vertrauenswürdige Proxies konfiguriert sind.
    forwardedOptions.KnownNetworks.Clear();
    forwardedOptions.KnownProxies.Clear();

    foreach (var proxy in siteOptions.KnownProxies)
    {
        if (System.Net.IPAddress.TryParse(proxy?.Trim(), out var address))
        {
            forwardedOptions.KnownProxies.Add(address);
        }
    }

    app.UseForwardedHeaders(forwardedOptions);
}

// Compress responses early so static files and Razor output benefit.
app.UseResponseCompression();

if (!app.Environment.IsDevelopment())
{
    // Fehlerbehandlung: API-Aufrufe erhalten JSON-ProblemDetails, die
    // Razor-Pages-Oberfläche weiterhin die HTML-Fehlerseite /Error.
    app.UseExceptionHandler(exceptionHandlerApp =>
    {
        exceptionHandlerApp.Run(async context =>
        {
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                await ApiProblems.WriteAsync(context.Response, ApiProblems.Internal());
            }
            else
            {
                context.Response.Redirect("/Error");
            }
        });
    });
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

// Serves runtime-uploaded media from wwwroot/uploads in local dev.
app.UseStaticFiles();

app.UseRouting();

// Anfragen-Drosselung der Management-API (Policy "api", pro Client-IP).
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

// OpenAPI-Dokumentation der Management-API: Die maschinenlesbare Spec bleibt immer
// erreichbar (Interface für KI-Clients); die interaktive UI ist zusätzlich in der
// Entwicklung aktiv und in Produktion über Api:SwaggerUiEnabled zuschaltbar.
app.UseSwagger();
if (apiOptions.SwaggerUiEnabled || app.Environment.IsDevelopment())
{
    app.UseSwaggerUI(c =>
        c.SwaggerEndpoint($"/swagger/{SwaggerSetup.DocumentName}/swagger.json", SwaggerSetup.Title));
}

app.MapStaticAssets();
app.MapControllers();
app.MapRazorPages()
   .WithStaticAssets();

// Die frühere Akten-Liste (/Articles) ging in der Suchseite auf: dauerhafte
// Weiterleitung mit Erhalt aller Filter-Parameter (die Namen sind identisch).
app.MapGet("/Articles", (HttpRequest request) =>
    Results.Redirect($"/Suche{request.QueryString.Value}", permanent: true));

// ---------------------------------------------------------------------------
// SEO: Sitemap und robots.txt
// ---------------------------------------------------------------------------

// Sitemap der öffentlich sichtbaren Inhalte (statische Seiten, veröffentlichte
// Artikel, Linklisten). Wird bei jeder Anfrage frisch aus der Datenbank
// erzeugt, damit neue Beiträge ohne Neustart sofort auffindbar sind.
//
// Gecacht wird das Ergebnis kurz (5 Minuten): Suchmaschinen-Crawler fragen
// die Sitemap mehrfach ab, und jeder Abruf wäre sonst eine Datenbankabfrage.
// Der Cache ist im Arbeitsspeicher — nach einem Neustart ist er leer, was
// unkritisch ist, weil dann ohnehin neu aufgebaut wird.
const string SitemapCacheKeyPrefix = "seo:sitemap:";

app.MapGet("/sitemap.xml", async (
    HttpContext context,
    SitemapBuilder sitemap,
    IMemoryCache cache,
    IOptions<SiteOptions> siteOptions,
    CancellationToken ct) =>
{
    var site = siteOptions.Value;
    var baseUrl = site.HasPublicBaseUrl
        ? site.NormalizedPublicBaseUrl
        : $"{context.Request.Scheme}://{SiteOptions.StripWww(context.Request.Host.Value ?? string.Empty)}".TrimEnd('/');

    var cacheKey = SitemapCacheKeyPrefix + baseUrl;
    if (cache.TryGetValue<string>(cacheKey, out var cached) && cached is not null)
    {
        return Results.Content(cached, "application/xml; charset=utf-8");
    }

    var xml = await sitemap.BuildAsync(baseUrl, ct);
    cache.Set(cacheKey, xml, TimeSpan.FromMinutes(5));

    return Results.Content(xml, "application/xml; charset=utf-8");
});

// robots.txt: Sitemap verweisen, verwaltete Bereiche und Suchen ausschliessen.
app.MapGet("/robots.txt", (HttpContext context, IOptions<SiteOptions> siteOptions) =>
{
    var site = siteOptions.Value;
    var baseUrl = site.HasPublicBaseUrl
        ? site.NormalizedPublicBaseUrl
        : $"{context.Request.Scheme}://{SiteOptions.StripWww(context.Request.Host.Value ?? string.Empty)}".TrimEnd('/');

    var sb = new System.Text.StringBuilder();
    sb.AppendLine("User-agent: *");
    sb.AppendLine("Allow: /");
    sb.AppendLine("Disallow: /Account/");
    sb.AppendLine("Disallow: /Admin/");
    sb.AppendLine("Disallow: /Membership/");
    sb.AppendLine("Disallow: /Moderation/");
    sb.AppendLine("Disallow: /Donate/");
    sb.AppendLine("Disallow: /Suche");
    sb.AppendLine();
    sb.AppendLine($"Sitemap: {baseUrl}/sitemap.xml");

    return Results.Content(sb.ToString(), "text/plain; charset=utf-8");
});

// Ensure database is created/migrated, roles exist, and standard categories are seeded (idempotent).
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    if (db.Database.IsRelational())
    {
        await db.Database.MigrateAsync();
    }
    else
    {
        await db.Database.EnsureCreatedAsync();
    }

    // The system category "undefined" and the three legacy categories must exist
    // before any article is saved (idempotent, admin edits are preserved).
    await CategorySeeder.SeedAsync(db);

    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
    foreach (var roleName in Enum.GetNames<UserRole>())
    {
        if (!await roleManager.RoleExistsAsync(roleName))
        {
            await roleManager.CreateAsync(new IdentityRole<Guid>(roleName));
        }
    }
}

app.Run();

// Explizite Deklaration für Integrationstests (WebApplicationFactory).
public partial class Program { }
