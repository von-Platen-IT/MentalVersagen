using System.Net;
using System.Text.RegularExpressions;
using BlogCms.Domain.Entities;
using BlogCms.Domain.Enums;

namespace BlogCms.Web.Content;

/// <summary>
/// Renders a <see cref="VideoEmbed"/> as a compact thumbnail link. The link points
/// at the platform's public watch page and opens in a new tab; the thumbnail itself
/// comes from the cached oEmbed data or is derived from a strictly validated video
/// id. Unknown platforms and URLs without a recognizable id fall back to a plain
/// link (see 03-Medien-Upload-und-Embedding.md).
/// </summary>
public static class VideoEmbedRenderer
{
    // YouTube video ids are exactly 11 characters of [A-Za-z0-9_-].
    private static readonly Regex YouTubeIdRegex = new(
        @"(?:youtu\.be/|youtube\.com/(?:watch\?(?:.*&)?v=|embed/|shorts/|v/|live/))([A-Za-z0-9_-]{11})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Vimeo ids are numeric (optionally prefixed with /video/).
    private static readonly Regex VimeoIdRegex = new(
        @"vimeo\.com/(?:video/)?(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Renders a clickable thumbnail for the video. The snippet contains no iframe and
    /// no user-supplied HTML, only encoded values from validated URLs.
    /// </summary>
    public static string RenderThumbnail(VideoEmbed embed)
    {
        var watchUrl = ResolveWatchUrl(embed.Platform, embed.OriginalUrl);
        var thumbnailUrl = ResolveThumbnailUrl(embed.Platform, embed.OriginalUrl, embed.ThumbnailUrl);

        if (string.IsNullOrWhiteSpace(watchUrl) || string.IsNullOrWhiteSpace(thumbnailUrl))
        {
            return RenderLink(embed.OriginalUrl);
        }

        var safeHref = WebUtility.HtmlEncode(watchUrl);
        var safeSrc = WebUtility.HtmlEncode(thumbnailUrl);
        var safeTitle = WebUtility.HtmlEncode("Video in neuem Tab öffnen");

        return
            $"""
            <a class="mv-video-thumb" href="{safeHref}" target="_blank"
               rel="noopener noreferrer nofollow" title="{safeTitle}">
                <img src="{safeSrc}" alt="{safeTitle}" loading="lazy" decoding="async" />
                <span class="mv-video-thumb__play" aria-hidden="true">▶</span>
            </a>
            """;
    }

    /// <summary>Backwards-compatible alias for <see cref="RenderThumbnail"/>.</summary>
    public static string Render(VideoEmbed embed) => RenderThumbnail(embed);

    /// <summary>
    /// Resolves the image URL for a video thumbnail. A positive value stored by the
    /// oEmbed lookup wins; otherwise a YouTube thumbnail is derived from the video id.
    /// Returns <c>null</c> when no safe thumbnail can be produced.
    /// </summary>
    public static string? ResolveThumbnailUrl(VideoPlatform platform, string url, string? storedThumbnail)
    {
        if (!string.IsNullOrWhiteSpace(storedThumbnail)
            && Uri.TryCreate(storedThumbnail, UriKind.Absolute, out var stored)
            && (stored.Scheme == Uri.UriSchemeHttp || stored.Scheme == Uri.UriSchemeHttps))
        {
            return storedThumbnail;
        }

        return platform switch
        {
            VideoPlatform.YouTube => ResolveYouTubeId(url) is { } id
                ? $"https://i.ytimg.com/vi/{id}/hqdefault.jpg"
                : null,
            _ => null
        };
    }

    /// <summary>
    /// Builds the public URL that opens the video in a new tab. Falls back to the
    /// original URL when no id can be extracted.
    /// </summary>
    public static string ResolveWatchUrl(VideoPlatform platform, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        return platform switch
        {
            VideoPlatform.YouTube => ResolveYouTubeId(url) is { } id
                ? $"https://www.youtube.com/watch?v={id}"
                : url,
            VideoPlatform.Vimeo => ResolveVimeoId(url) is { } id
                ? $"https://vimeo.com/{id}"
                : url,
            _ => url
        };
    }

    /// <summary>
    /// Builds a trusted embed URL from the original URL by extracting a validated
    /// video id. Returns <c>null</c> when the platform cannot be embedded safely
    /// (e.g. X/TikTok, which deliver blockquote+script markup). Kept for callers that
    /// still want a player URL; the article page now renders thumbnails instead.
    /// </summary>
    public static string? ResolveEmbedUrl(VideoPlatform platform, string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        return platform switch
        {
            VideoPlatform.YouTube => ResolveYouTubeId(url) is { } id
                ? $"https://www.youtube-nocookie.com/embed/{id}"
                : null,
            VideoPlatform.Vimeo => ResolveVimeoId(url) is { } id
                ? $"https://player.vimeo.com/video/{id}"
                : null,
            _ => null
        };
    }

    private static string? ResolveYouTubeId(string url)
    {
        var match = YouTubeIdRegex.Match(url);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string? ResolveVimeoId(string url)
    {
        var match = VimeoIdRegex.Match(url);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static string RenderLink(string url)
    {
        var link = WebUtility.HtmlEncode(url);
        return $"<p><a href=\"{link}\" target=\"_blank\" rel=\"noopener noreferrer nofollow\">{link}</a></p>";
    }
}
