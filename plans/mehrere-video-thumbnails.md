# Plan: Mehrere Video-Thumbnails pro Artikel

## Ziel

- Mehrere Video-URLs pro Artikel erfassen (eine URL pro Zeile im Admin-Formular).
- Keine große iframe-Vorschau mehr unter dem Artikeltext.
- Stattdessen eine kompakte Thumbnail-Reihe: **ein eigenes Thumbnail pro Video**.
- Klick auf ein Thumbnail öffnet das Video in einem **neuen Tab**.
- **Datenbankkompatibel:** keine Schema-Migration, bestehende `VideoEmbeds`-Zeilen bleiben gültig.

## Ist-Zustand und Ursache

| Ebene | Aktueller Zustand | Problem |
| --- | --- | --- |
| Datenbank | [`VideoEmbed`](../src/BlogCms.Domain/Entities/VideoEmbed.cs:9) ist 1:n zu [`Article.VideoEmbeds`](../src/BlogCms.Domain/Entities/Article.cs:86); [`ThumbnailUrl`](../src/BlogCms.Domain/Entities/VideoEmbed.cs:30) existiert bereits | Bereits mehrvideo-fähig – keine Migration nötig |
| Admin-Formular | Nur ein Feld [`VideoUrl`](../src/BlogCms.Web/Models/ArticleInputModel.cs:68) | Nur eine URL gleichzeitig erfassbar |
| Editor-Button | [`insertVideo()`](../src/BlogCms.Web/wwwroot/js/markdown-editor.js:230) setzt `field.value = url` | Jeder Klick überschreibt die vorherige URL |
| Anwendungsschicht | [`SetVideoEmbedAsync()`](../src/BlogCms.Infrastructure/Content/ArticleService.cs:755) löscht alle Embeds und legt genau einen Datensatz an | Vorherige Videos gehen verloren |
| Darstellung | [`VideoEmbedRenderer.Render()`](../src/BlogCms.Web/Content/VideoEmbedRenderer.cs:27) erzeugt einen großen iframe-Player | Unerwünschte Vorschau unter dem Text |

## Zielarchitektur

```mermaid
flowchart TD
    A[Admin-Formular: VideoUrls Textarea] --> B[ArticleInputModel.ParseVideoUrls]
    B --> C[ArticlePostRequest.VideoUrls Liste]
    C --> D[ArticlePostingService.ApplyMediaAsync]
    D --> E[IOEmbedService.ResolveAsync pro URL]
    E --> F[IArticleService.SetVideoEmbedsAsync Upsert]
    F --> G[(VideoEmbeds Tabelle 1:n)]
    G --> H[Details.cshtml]
    H --> I[VideoEmbedRenderer.RenderThumbnail]
    I --> J[Thumbnail-Link target _blank]
```

## Arbeitsschritte

### 1. Request-Modell auf mehrere URLs umstellen

Datei: [`ArticlePostRequest.cs`](../src/BlogCms.Infrastructure/Content/ArticlePostRequest.cs:24)

- Parameter `string? VideoUrl` durch `IReadOnlyList<string> VideoUrls` ersetzen.
- Statischen Parser `ParseVideoUrls(string? value)` ergänzen:
  - Trennung an Zeilenumbrüchen, Kommas und Semikolons.
  - Trimmen, leere Einträge verwerfen.
  - Nur absolute `http`/`https`-URLs akzeptieren (`Uri.TryCreate` + Schema-Prüfung).
  - Duplikate case-insensitiv entfernen.
- Alle Konstruktoraufrufe anpassen (Web, API, Tests).

### 2. Persistenz: Upsert statt Delete-and-Insert

Datei: [`ArticleService.cs`](../src/BlogCms.Infrastructure/Content/ArticleService.cs:174)

- Interface-Methode ersetzen durch:
  `Task SetVideoEmbedsAsync(Guid articleId, IReadOnlyList<VideoEmbedInput> videos, CancellationToken ...)`.
- Neues Record `VideoEmbedInput(string Url, OEmbedResult Resolved)` (z. B. in `ArticleService.cs`).
- Implementierung:
  - Bestehende `VideoEmbeds` des Artikels laden.
  - Nach normalisierter URL (trim, case-insensitiv) abgleichen.
  - Vorhandene URLs aktualisieren (Plattform, EmbedHtml, ThumbnailUrl), neue hinzufügen.
  - Nicht mehr vorhandene URLs entfernen.
  - Ein `SaveChangesAsync` am Ende.
- Vorteil: Unveränderte Videos behalten ihre gecachten oEmbed-Daten, kein unnötiger Neuabruf.

### 3. Posting-Service anpassen

Datei: [`ArticlePostingService.cs`](../src/BlogCms.Infrastructure/Content/ArticlePostingService.cs:205)

- In `ApplyMediaAsync` den Einzelvideo-Block ersetzen:
  - Für jede URL aus `request.VideoUrls` `IOEmbedService.ResolveAsync` aufrufen.
  - Fehler pro URL isolieren (try/catch), Fallback `OEmbedResult(DetectPlatform(url), false, null, null)`.
  - Optional parallel mit `Task.WhenAll`, Ergebnisse in stabiler Reihenfolge.
  - `SetVideoEmbedsAsync` mit der Liste aufrufen.
- `clearVideoWhenEmpty` beibehalten: leere Liste löscht beim Bearbeiten alle Embeds.

### 4. Renderer auf Thumbnails umstellen

Datei: [`VideoEmbedRenderer.cs`](../src/BlogCms.Web/Content/VideoEmbedRenderer.cs:27)

- Neue Methode `RenderThumbnail(VideoEmbed embed)`:
  - Erzeugt `<a class="mv-video-thumb" href="{watchUrl}" target="_blank" rel="noopener noreferrer nofollow">`.
  - Enthält `<img src="{thumbnailUrl}" alt="Video" loading="lazy" decoding="async" />`.
  - Play-Overlay `<span class="mv-video-thumb__play" aria-hidden="true">▶</span>`.
  - Alle URLs/Alt-Texte HTML-encoden.
- Neue Methode `ResolveThumbnailUrl(VideoPlatform platform, string url, string? storedThumbnail)`:
  - Gespeicherte `ThumbnailUrl` bevorzugen, sofern `http`/`https`.
  - YouTube: aus validierter Video-ID `https://i.ytimg.com/vi/{id}/hqdefault.jpg` ableiten.
  - Vimeo: kein vorhersagbares Thumbnail → `null`.
  - Sonst `null`.
- Neue Methode `ResolveWatchUrl(VideoPlatform platform, string url)`:
  - YouTube: `https://www.youtube.com/watch?v={id}`.
  - Vimeo: `https://vimeo.com/{id}`.
  - Sonst Original-URL.
- Fallback ohne Thumbnail: Textlink wie bisher (`RenderLink`).
- `ResolveEmbedUrl` kann für bestehende Tests/Kompatibilität erhalten bleiben, wird aber nicht mehr für die Anzeige genutzt.

### 5. Artikel-Detailseite umstellen

Datei: [`Details.cshtml`](../src/BlogCms.Web/Pages/Articles/Details.cshtml:150)

- iframe-Block ersetzen durch eine Sektion mit Thumbnail-Reihe:
  - `<section class="mv-doc mt-3" aria-label="Videos dieser Akte">`
  - Überschrift `Videos dieser Akte` (konsistent zu `Bilder dieser Akte`).
  - `<div class="mv-video-thumbs">` mit `@foreach (var video in article.VideoEmbeds)` und `RenderThumbnail(video)`.

### 6. Styles ergänzen

Datei: [`site.css`](../src/BlogCms.Web/wwwroot/css/site.css:1705) (nahe `.mv-gallery`)

- `.mv-video-thumbs`: Flex-Reihe mit `flex-wrap` und `gap`.
- `.mv-video-thumb`: ca. 160 px breit, `aspect-ratio: 16 / 9`, Rahmen, Overflow versteckt.
- `.mv-video-thumb img`: `width/height: 100%`, `object-fit: cover`.
- `.mv-video-thumb__play`: zentriertes Play-Symbol mit halbtransparentem Hintergrund.
- Hover/Focus: roter Glow analog `.mv-gallery__item`.
- Mobile: zwei Thumbnails pro Zeile bzw. volle Breite.

### 7. Admin-Formular umstellen

Datei: [`_ArticleForm.cshtml`](../src/BlogCms.Web/Pages/Admin/Articles/_ArticleForm.cshtml:63)

- Label `Video-URLs (eine pro Zeile)`.
- `<input asp-for="VideoUrl">` durch `<textarea asp-for="VideoUrls" rows="3">` ersetzen.
- Hinweistext: eine URL pro Zeile, jedes Video erscheint als Thumbnail, Klick öffnet neuen Tab.
- Tooltip entsprechend aktualisieren.

### 8. Input-Model und Edit-Seite anpassen

Datei: [`ArticleInputModel.cs`](../src/BlogCms.Web/Models/ArticleInputModel.cs:67)

- `VideoUrl` durch `VideoUrls` (string, mehrzeilig) ersetzen.
- In `ToRequest` `ArticlePostRequest.ParseVideoUrls(VideoUrls)` übergeben.

Datei: [`Edit.cshtml.cs`](../src/BlogCms.Web/Pages/Admin/Articles/Edit.cshtml.cs:92)

- `VideoUrls = string.Join("\n", article.VideoEmbeds.Select(v => v.OriginalUrl))`.

### 9. Markdown-Editor-Button anpassen

Datei: [`markdown-editor.js`](../src/BlogCms.Web/wwwroot/js/markdown-editor.js:230)

- Feld-ID auf `VideoUrls` ändern.
- URL **anhängen** statt überschreiben (Zeilenumbruch als Trenner, Duplikate vermeiden).
- Markdown-Verweis an Cursorposition weiterhin einfügen.

### 10. Management-API erweitern (abwärtskompatibel)

Datei: [`ArticleApiModels.cs`](../src/BlogCms.Web/Models/Api/ArticleApiModels.cs:86)

- `ArticleWriteModel`: neues `List<string> VideoUrls` ergänzen; `VideoUrl` als veraltetes Einzelfeld beibehalten.
- `ArticleReadModel`: neues `List<string> VideoUrls` ergänzen; `VideoUrl` weiterhin mit erstem Eintrag befüllen.
- `FromEntity`: `VideoUrls` aus allen Embeds, `VideoUrl` aus dem ersten.

Datei: [`ManagementArticlesController.cs`](../src/BlogCms.Web/Controllers/ManagementArticlesController.cs:352)

- `VideoUrls` aus `model.VideoUrls` plus optionalem `model.VideoUrl` zusammenführen, deduplizieren.

### 11. Tests aktualisieren und ergänzen

Datei: [`ContentTests.cs`](../tests/BlogCms.Tests/ContentTests.cs:276)

- `VideoEmbedRendererTests` anpassen:
  - `ResolveThumbnailUrl` nutzt gespeicherte URL.
  - `ResolveThumbnailUrl` leitet YouTube-Thumbnail ab.
  - `ResolveWatchUrl` baut YouTube-Watch-URL.
  - `RenderThumbnail` enthält `<a`, `target="_blank"`, `<img`, **kein** `<iframe`.
  - Fallback auf Textlink ohne Thumbnail.
- Neue Tests für `ArticlePostRequest.ParseVideoUrls` (Zeilen, Kommas, Duplikate, ungültige Schemata).

Datei: [`ArticlePostingTests.cs`](../tests/BlogCms.Tests/ArticlePostingTests.cs:242)

- Bestehenden Test auf `VideoUrls: []` umstellen.
- Neuer Test: mehrere URLs erzeugen mehrere `VideoEmbed`-Zeilen.
- Neuer Test: unveränderte URL bleibt beim Update erhalten (kein Duplikat).
- Alle `new ArticlePostRequest(...)`-Aufrufe an die neue Signatur anpassen.

Optional: [`ManagementArticlesControllerTests.cs`](../tests/BlogCms.Tests/ManagementArticlesControllerTests.cs) um `videoUrls`-Array ergänzen.

### 12. Dokumentation aktualisieren

- [`docs/02-admin-artikelverwaltung.md`](../docs/02-admin-artikelverwaltung.md): mehrere Video-URLs, Thumbnail-Verhalten.
- [`docs/05-management-api.md`](../docs/05-management-api.md): `videoUrls`-Array, `videoUrl` als veraltet markieren.
- [`03-Medien-Upload-und-Embedding.md`](../03-Medien-Upload-und-Embedding.md): Darstellung als Thumbnail statt iframe.

### 13. Build und Tests

- `dotnet build src/BlogCms.slnx`
- `dotnet test tests/BlogCms.Tests/BlogCms.Tests.csproj`

## Datenbank-Kompatibilität

- **Keine Migration erforderlich.**
- `VideoEmbeds` bleibt eine 1:n-Beziehung mit vorhandenen Spalten `OriginalUrl`, `EmbedHtml`, `ThumbnailUrl`.
- Bestehende Artikel mit genau einem Video funktionieren unverändert weiter.
- Die API bleibt über das Einzelfeld `videoUrl` abwärtskompatibel.

## Risiken und Hinweise

- **oEmbed-Aufrufe:** Pro neuer URL ein HTTP-Request beim Speichern. Der 24h-Cache in [`OEmbedService`](../src/BlogCms.Infrastructure/Media/OEmbedService.cs:28) greift; unveränderte URLs werden durch das Upsert nicht erneut aufgelöst.
- **YouTube-Thumbnails:** `i.ytimg.com` ist praktisch stabil, aber nicht offiziell garantiert. Ohne ableitbares Thumbnail greift der Textlink-Fallback.
- **Datenschutz:** Thumbnails werden direkt von YouTube geladen (IP-Übertragung). Das ist bei eingebetteten Videos ohnehin der Fall; ein Proxy wäre ein separates Thema.
- **`EmbedHtml`:** Bleibt in der Datenbank erhalten, wird für die Anzeige aber nicht mehr benötigt. Kein Schema-Bruch.
