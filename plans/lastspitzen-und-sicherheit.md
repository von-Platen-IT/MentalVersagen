# Plan: Lastspitzen abfangen und Sicherheitslücken schließen

Grundlage: [`mentalversagen-agenten-auftrag.md`](mentalversagen-agenten-auftrag.md).
Ausgangsstand: `80c6689`. Die Testsuite hat aktuell **301 Tests** (der Auftrag
nennt 243 — das ist veraltet).

## 0. Spielregeln

- Kleine, thematisch getrennte Commits mit deutschem Präfix (`perf:`, `fix:`, `docs:`).
- Vor jedem Commit: `dotnet test tests/BlogCms.Tests/BlogCms.Tests.csproj -v q --nologo`.
- Migrationen additiv und rückwärtskompatibel; die App wendet sie beim Start an.
- Management-API nicht brechen: bestehende Felder/Parameter behalten, neue optional.
- Doku unter `docs/` aktualisieren, wenn sich Verhalten ändert.
- Keine Produktivsysteme, keine echten Secrets, keine Deploys.

---

## Phase 1 — Datenbank-Indizes und Suche (C, B)

### Aufgabe C — Index für „veröffentlicht, neueste zuerst"

**Dateien:** `ArticleConfiguration.cs`, neue Migration.

- Partieller Index auf `Articles(PublishedAt DESC)` mit Filter
  `"Status" = 'Published' AND "PublishedAt" IS NOT NULL`.
- Wichtig: Enums werden als **String** gespeichert (siehe `AppDbContext`), daher
  lautet der Filter `'Published'`, nicht `2`.
- In EF Core:
  ```csharp
  builder.HasIndex(a => a.PublishedAt)
      .HasDatabaseName("IX_Articles_Published")
      .HasFilter("\"Status\" = 'Published' AND \"PublishedAt\" IS NOT NULL");
  ```
- Kommentar in der Konfiguration: warum der Index existiert.
- Migration `AddPublishedArticleIndex` (nur `CreateIndex`/`DropIndex`).

**Fertig, wenn:** `EXPLAIN` der Startseiten-Abfrage den Index nutzt; App startet
mit der Migration.

### Aufgabe B — Volltextsuche

**Dateien:** `ArticleConfiguration.cs`, `ArticleService.cs`, neue Migration,
`ContentTests.cs`/`ArticleFilterTests.cs`.

**Entscheidung:** PostgreSQL-Volltextsuche über eine **generierte `tsvector`-Spalte**
mit GIN-Index. **Kein** `pg_trgm` in der Migration, weil `CREATE EXTENSION`
Superuser-Rechte braucht und die App sonst nicht startet. Teilwort-Treffer sind
damit nicht garantiert; das wird dokumentiert.

- Migration per `migrationBuilder.Sql`:
  ```sql
  ALTER TABLE "Articles" ADD COLUMN "SearchVector" tsvector
    GENERATED ALWAYS AS (
      to_tsvector('german'::regconfig,
        coalesce("Title",'') || ' ' || coalesce("Excerpt",'') || ' ' || coalesce("ContentMarkdown",''))
    ) STORED;
  CREATE INDEX "IX_Articles_SearchVector" ON "Articles" USING GIN ("SearchVector");
  ```
- Im Modell als **Shadow-Property** `NpgsqlTsVector SearchVector` in
  `ArticleConfiguration` (Domain bleibt Npgsql-frei).
- Abfrage in `SearchPublishedAsync`:
  ```csharp
  var tsQuery = EF.Functions.WebSearchToTsQuery("german", searchTerm);
  articles = articles.Where(a =>
      EF.Property<NpgsqlTsVector>(a, "SearchVector").Matches(tsQuery));
  ```
- Leerer/kurzer Suchbegriff: wie bisher keine Suche.
- Die bestehende `ToLower().Contains(...)`-Suche wird ersetzt.
- Tests: Umlaute, Mehrwortsuche, leerer Begriff, bestehende Filtertests.

**Fertig, wenn:** `EXPLAIN (ANALYZE, BUFFERS)` den GIN-Index nutzt; Tests grün.

---

## Phase 2 — Aufrufzähler puffern (A)

**Dateien:** neu `Infrastructure/Activity/ViewCounter.cs`,
`ViewCountFlushService.cs`; `Program.cs`; `Details.cshtml.cs`;
`ActivityLogEntry.cs`/Konfiguration; Migration; Tests.

**Entscheidung Protokoll:** `ActivityLogEntry` erhält ein additives Feld
`Count` (int, Default 1). Der Flush schreibt **einen** Eintrag pro Artikel und
Flush-Zeitraum mit `Count = delta`. Die Auswertung summiert `Count` statt
`Count()`. Das erhält exakte Aufrufzahlen und hält die Tabelle klein.

- `IViewCounter`/`ViewCounter` (Singleton):
  - `ConcurrentDictionary<Guid, long>`.
  - `Add(Guid articleId)`.
  - `TryDrain(out IReadOnlyDictionary<Guid,long>)` — atomar leeren.
  - Optional Dedupe: `(userId ?? hash(ip+ua), articleId)` pro 30 Minuten.
- `ViewCountFlushService` (BackgroundService, Vorbild `NewsletterCleanupService`):
  - Intervall `ViewCounts:FlushSeconds` (Standard 30).
  - Pro Artikel:
    ```csharp
    await _db.Articles.Where(a => a.Id == id)
        .ExecuteUpdateAsync(s => s.SetProperty(a => a.ViewCount, a => a.ViewCount + delta), ct);
    ```
  - Ein `ActivityLogEntry` pro Artikel mit `Count = delta`.
  - Fehler abfangen, loggen, Zähler beim nächsten Lauf erneut versuchen.
  - `StopAsync`/`IHostApplicationLifetime` für einen letzten Flush.
- `Program.cs`: `AddSingleton<IViewCounter, ViewCounter>()`,
  `AddHostedService<ViewCountFlushService>()`.
- `Details.cshtml.cs`: `_activity.LogArticleViewAsync(...)` durch
  `_viewCounter.Add(article.Id)` ersetzen.
- Migration `AddActivityLogCount` (`Count` int, Default 1).
- Doku: max. `FlushSeconds` Zählungen können bei Absturz verloren gehen.

**Fertig, wenn:** Seitenaufruf löst keine Schreibabfrage aus (SQL-Log);
Test: N×`Add` → ein Flush mit Summe N; Test: Stop flusht; `ExecuteUpdate`
statt `++`; Tests grün.

---

## Phase 3 — Verwaltungsliste und Auswertung (D, E)

### Aufgabe D — Serverseitige Blätterung

**Dateien:** `ArticleService.cs`, `Admin/Articles/Index.cshtml.cs`,
`ManagementArticlesController.cs`, Tests.

- Neue Signatur:
  ```csharp
  Task<(IReadOnlyList<Article> Items, int TotalCount)> GetForManagementAsync(
      Guid? authorId, ArticleStatus? statusFilter, string? search,
      int page, int pageSize, CancellationToken ct = default);
  ```
- Intern `CountAsync` + `Skip/Take`, Sortierung `UpdatedAt DESC`.
- `GetForAdminAsync`/`GetForAuthorAsync` anpassen (oder entfernen, falls ungenutzt).
- Admin-Seite: `page` aus Query-String, Seitengröße wie bisher; Pager rendern.
- Controller: neue Signatur, `total` bleibt in `PagedResponse`.
- Test: `pageSize=5` liefert max. 5, `total` ist die Gesamtzahl.

### Aufgabe E — Auswertung in SQL

**Dateien:** `ActivityLogService.cs`, `ActivityLogTests.cs`.

- `GetOverviewAsync`: `GroupBy`/`Count`/`Sum` als Projektion, nur Aggregate
  materialisieren. `recent` bleibt auf 50 Zeilen begrenzt.
- `GetArticleViewHistoryAsync`: `GroupBy(ArticleId)` + `Sum(Count)` + `Max(CreatedAt)`
  in SQL; Tagesverlauf als zweite aggregierte Abfrage.
- Mit `ActivityLogEntry.Count` aus Phase 2 rechnen.
- Anzeige `/Admin/Activity` muss dieselben Zahlen liefern.

---

## Phase 4 — Rendering zwischenspeichern (F)

**Dateien:** neu `Infrastructure/Content/ArticleHtmlCache.cs`;
`Details.cshtml.cs`; `Program.cs`; Tests.

- `IArticleHtmlCache` mit `GetOrRender(Article article)`.
- Schlüssel `article-html:{id}:{UpdatedAt.Ticks}`, absolute Frist 1 Stunde,
  `Size = 1`.
- `IMemoryCache` wird geteilt; prozesslokal (bei mehreren Instanzen rendert jede
  einmal — im Kommentar festhalten).
- Beim Update/Delete ist der neue `UpdatedAt`-Schlüssel ein anderer; alte
  Einträge laufen ab. Zusätzlich Größenbegrenzung aus Aufgabe M.
- Test: zwei Aufrufe rendern nur einmal (Zähler im Renderer); nach Bearbeitung
  neuer Text.

---

## Phase 5 — Sicherheit (G, H, I, K)

### Aufgabe G — Proxy-Vertrauen härten

**Dateien:** `Program.cs`, `SiteOptions.cs`/`SiteOptionsTests.cs`,
`HttpContextExtensions.cs`, `docs/08-oeffentliche-basis-url.md`.

- Beim Start warnen, wenn `UseForwardedHeaders` aktiv und `KnownProxies` leer:
  „Site:KnownProxies ist leer, aber UseForwardedHeaders ist aktiv — es wird
  jedem Proxy vertraut. Die IP-Drosseln sind damit umgehbar. Bitte
  Site__KnownProxies setzen.“
- Test für die Warnung (SiteOptionsTests oder neuer Test).
- Doku: `Site__KnownProxies`, nginx `X-Forwarded-For` auf `$remote_addr`
  überschreiben, Folgen ohne Konfiguration.
- Optional: `GetClientIp` liest `X-Forwarded-For` nur, wenn die Verbindung von
  einem konfigurierten Proxy kommt.

### Aufgabe H — Newsletter drosseln und Captcha

**Dateien:** neu `Security/NewsletterThrottle.cs`; `Newsletter/Subscribe.cshtml.cs`
und `.cshtml`; `Program.cs`; `NewsletterTests.cs`.

- `INewsletterThrottle`/`MemoryCacheNewsletterThrottle` analog `ContactThrottle`
  (1 Minute, 3 Versuche pro IP).
- `OnPostAsync`: zuerst `TryAcquire`; bei Überschreitung neutrale Erfolgsmeldung.
- Captcha wie im Kontaktformular (`ICaptchaService`, `IssueCaptcha`,
  `ValidateCaptcha`, Token-Feld) und Honeypot `ExtraField`.
- View: Captcha-Frage, Antwortfeld, Token, Honeypot.
- Tests: Drosselung greift, falsches Captcha wird abgewiesen, gültige Anmeldung
  funktioniert.

### Aufgabe I — Bildfläche begrenzen

**Dateien:** `MediaOptions.cs`, `ImageProcessor.cs`, Tests.

- `MediaOptions.MaxPixels` (Default 50_000_000).
- In `Process`: zuerst `probe.Ping(input)`, `Width*Height` prüfen, bei
  Überschreitung `null`; danach `input.Position = 0` und vollständig laden.
- `MagickNET.SetResourceLimits` (Memory/Area) setzen.
- Tests: kleines Bild mit zu vielen Pixeln wird abgelehnt; erlaubte Bilder
  funktionieren.

### Aufgabe K — Anmelde-Cookie absichern

**Dateien:** `Program.cs`, `SiteOptions.cs`, Doku.

- `Cookie.HttpOnly = true`, `SameSite = Lax`,
  `SecurePolicy = Always` (konfigurierbar über `Site:CookieSecure`, in
  Development `false`, damit HTTP lokal funktioniert).
- Doku: `Site__CookieSecure`.

---

## Phase 6 — Kleinkram (J, L, M, N)

### Aufgabe J — Fehler protokollieren

- `ArticlePostingService`: `ILogger<ArticlePostingService>` injizieren,
  `_logger.LogError(ex, ...)` in den catch-Blöcken; Meldung an den Autor
  unverändert.
- `StripeMembershipService`: `ILogger` ergänzen, Fehler loggen, `return null`
  behalten.

### Aufgabe L — Gleichzeitiges Bewerten

- `RatingService`: `DbUpdateException` abfangen, vorhandene Bewertung laden und
  aktualisieren (idempotent). Test: zwei Bewertungen desselben Nutzers
  hintereinander erzeugen keinen Fehler.

### Aufgabe M — Speicher begrenzen

- `AddMemoryCache(new MemoryCacheOptions { SizeLimit = ... })`.
- Alle `IMemoryCache.Set`-Aufrufe mit `Size = 1` versehen:
  `OEmbedService`, `SitemapBuilder`, `ContactThrottle`,
  `PasswordResetThrottle`, `RegistrationThrottle`, `NewsletterThrottle`,
  `ArticleHtmlCache`.
- Ohne `Size` speichert ein Cache mit `SizeLimit` nichts.

### Aufgabe N — Antworten komprimieren

- `AddResponseCompression` (Brotli/Gzip) und `UseResponseCompression`.
- Kein Output-Caching für Paywall-/Auth-Seiten; optional nur für anonyme
  Listen, aber im Zweifel weglassen und dokumentieren.
- Prüfung: `curl -H 'Accept-Encoding: br,gzip' -sI ... | grep -i content-encoding`.

---

## Teststrategie

| Bereich | Tests |
|---|---|
| A | `ViewCounterTests` (neu): Summe, Drain, Stop-Flush |
| B | `ContentTests`/`ArticleFilterTests`: Umlaute, Mehrwort, leer |
| C | Migration/EXPLAIN (manuell), Build |
| D | `ManagementArticlesControllerTests`: pageSize/total |
| E | `ActivityLogTests`: Aggregatzahlen |
| F | `ArticleHtmlCacheTests` (neu): einmal rendern, Update |
| G | `SiteOptionsTests`: Warnung |
| H | `NewsletterTests`: Drossel, Captcha, Erfolg |
| I | `MagickImageProcessorTests`/`MediaUploadLimitTests`: MaxPixels |
| J | Build/Logs |
| K | Build/Config |
| L | `RatingTests` (neu/erweitert) |
| M | Build/Config |
| N | manueller curl-Test |

---

## Reihenfolge

1. C (Index) und B (Suche).
2. A (Aufrufzähler).
3. D (Blättern) und E (Auswertung).
4. F (Rendering-Cache).
5. G, H, I, K.
6. J, L, M, N.

## Bericht am Ende

- Testanzahl vorher/nachher, Befehl und Ausgabe.
- Migrationsdateien und Inhalt.
- Messungen: SQL pro Beitragsaufruf (A), EXPLAIN Suche (B) und Startseite (C),
  LIMIT/OFFSET (D).
- Geänderte/neue Doku.
- Bewusste Nicht-Umsetzungen mit Begründung (z. B. `pg_trgm`, Output-Caching).
