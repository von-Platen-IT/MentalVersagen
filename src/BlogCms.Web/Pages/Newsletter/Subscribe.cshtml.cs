using System.ComponentModel.DataAnnotations;
using BlogCms.Web.Extensions;
using BlogCms.Web.Security;
using BlogCms.Domain.Entities;
using BlogCms.Infrastructure.Captcha;
using BlogCms.Infrastructure.Email;
using BlogCms.Infrastructure.Newsletter;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace BlogCms.Web.Pages.Newsletter;

public class SubscribeModel : PageModel
{
    private readonly INewsletterService _newsletterService;
    private readonly IAppEmailSender _emailSender;
    private readonly UserManager<User> _userManager;
    private readonly ICaptchaService _captcha;
    private readonly INewsletterThrottle _throttle;
    private readonly ILogger<SubscribeModel> _logger;

    public SubscribeModel(
        INewsletterService newsletterService,
        IAppEmailSender emailSender,
        UserManager<User> userManager,
        ICaptchaService captcha,
        INewsletterThrottle throttle,
        ILogger<SubscribeModel> logger)
    {
        _newsletterService = newsletterService;
        _emailSender = emailSender;
        _userManager = userManager;
        _captcha = captcha;
        _throttle = throttle;
        _logger = logger;
    }

    [BindProperty]
    [Required(ErrorMessage = "Bitte eine E-Mail-Adresse angeben.")]
    [EmailAddress(ErrorMessage = "Keine gültige E-Mail-Adresse.")]
    [Display(Name = "E-Mail")]
    public string Email { get; set; } = string.Empty;

    /// <summary>Answer to the arithmetic captcha question.</summary>
    [BindProperty]
    [Display(Name = "Sicherheitsabfrage")]
    public string? CaptchaAnswer { get; set; }

    /// <summary>Signed token carrying the expected captcha answer.</summary>
    [BindProperty]
    public string? CaptchaToken { get; set; }

    /// <summary>Honeypot field: hidden from humans, must stay empty.</summary>
    [BindProperty]
    public string? ExtraField { get; set; }

    public string CaptchaQuestion { get; private set; } = string.Empty;

    public string? Message { get; private set; }

    public void OnGet()
    {
        IssueCaptcha();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        // Drosselung: begrenzt die Anmeldeversuche pro IP-Adresse. Bei
        // Überschreitung gibt es eine neutrale Erfolgsmeldung, damit ein Bot
        // keinen Hinweis auf die Sperre erhält.
        if (!_throttle.TryAcquire(HttpContext.GetClientIp()))
        {
            Message = "Fast fertig: Bitte bestätige den Link in der soeben gesendeten E-Mail.";
            IssueCaptcha();
            ModelState.Clear();
            return Page();
        }

        // Honeypot: Bots füllen jedes Feld. Erfolg vortäuschen, nichts versenden.
        if (!string.IsNullOrWhiteSpace(ExtraField))
        {
            _logger.LogWarning("Newsletter-Anmeldung: Honeypot ausgelöst, Anfrage verworfen.");
            Message = "Fast fertig: Bitte bestätige den Link in der soeben gesendeten E-Mail.";
            IssueCaptcha();
            ModelState.Clear();
            return Page();
        }

        ValidateCaptcha();

        if (!ModelState.IsValid)
        {
            IssueCaptcha();
            return Page();
        }

        Guid? userId = _userManager.GetUserId(User) is { } id && Guid.TryParse(id, out var parsed)
            ? parsed
            : null;

        var result = await _newsletterService.SubscribeAsync(Email, userId, cancellationToken);

        if (result.AlreadyConfirmed)
        {
            Message = "Diese E-Mail-Adresse ist bereits für den Newsletter angemeldet.";
            return Page();
        }

        // Absolute Links für die E-Mail: öffentliche Basis-URL (Site__PublicBaseUrl
        // oder Schema/Host inkl. X-Forwarded-Proto/Host) + relativer Seitenpfad.
        var baseUrl = HttpContext.GetPublicBaseUrl();
        var confirmUrl = baseUrl + Url.Page("/Newsletter/Confirm", null, new { token = result.Token });
        var unsubscribeUrl = baseUrl + Url.Page("/Newsletter/Unsubscribe", null, new { token = result.Token });

        var html =
            $"""
            <p>Bitte bestätige deine Newsletter-Anmeldung (Double-Opt-in):</p>
            <p><a href="{confirmUrl}">Anmeldung bestätigen</a></p>
            <hr />
            <p style="font-size:12px">Kein Interesse? <a href="{unsubscribeUrl}">Abmelden</a></p>
            """;

        // Das Abo besteht zu diesem Zeitpunkt bereits. Ein Versandfehler darf es
        // daher nicht verwerfen — der Nutzer bekommt stattdessen eine klare Meldung.
        try
        {
            await _emailSender.SendAsync(Email, "Newsletter-Anmeldung bestätigen", html, cancellationToken);
            Message = "Fast fertig: Bitte bestätige den Link in der soeben gesendeten E-Mail.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Bestätigungs-E-Mail für das Newsletter-Abo konnte nicht gesendet werden.");
            Message = "Die Bestätigungs-E-Mail konnte gerade nicht versendet werden. Bitte später erneut versuchen.";
        }

        ModelState.Clear();
        return Page();
    }

    private void IssueCaptcha()
    {
        var challenge = _captcha.Issue();
        CaptchaQuestion = challenge.Question;
        CaptchaToken = challenge.Token;
        CaptchaAnswer = null;

        ModelState.Remove(nameof(CaptchaToken));
        ModelState.Remove(nameof(CaptchaAnswer));
    }

    private void ValidateCaptcha()
    {
        var result = _captcha.Validate(CaptchaToken, CaptchaAnswer);
        if (result == CaptchaResult.Valid)
        {
            return;
        }

        var message = result switch
        {
            CaptchaResult.TooFast => "Bitte nimm dir einen Moment Zeit für die Sicherheitsabfrage.",
            CaptchaResult.Expired => "Die Sicherheitsabfrage ist abgelaufen. Bitte löse die neue Aufgabe.",
            CaptchaResult.InvalidToken => "Die Sicherheitsabfrage ist ungültig. Bitte löse die neue Aufgabe.",
            _ => "Die Antwort auf die Sicherheitsabfrage ist nicht korrekt."
        };

        ModelState.AddModelError(nameof(CaptchaAnswer), message);
    }
}
