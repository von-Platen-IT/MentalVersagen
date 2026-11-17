# Auftrag für den Coding-Agenten: MentalVersagen — Lastspitzen abfangen und Sicherheitslücken schließen

| | |
|---|---|
| **Projekt** | MentalVersagen — ASP.NET Core Razor Pages (.NET 10), EF Core + PostgreSQL, Magick.NET |
| **Repo** | github.com/von-Platen-IT/MentalVersagen, Branch `main` |
| **Projektordner** | `~/webprojects/MentalVersagen` |
| **Ausgangsstand** | `80c6689` |
| **Auftragsstand** | 17.11.2026 |
| **Grundlage** | Codeprüfung; alle Datei- und Methodenangaben wurden am Code nachgeprüft |

> Dies ist ein Arbeitsauftrag, keine Beschreibung von Erledigtem. Auf dem Produktivserver läuft noch
> `a95ad80` — zwei Commits älter als der Ausgangsstand.

## Überblick

| # | Aufgabe | Gewicht | Art |
|---|---|---|---|
| A | Aufrufzähler puffern und gebündelt schreiben | hoch | Last |
| B | Suche indexfähig machen (Volltextsuche) | hoch | Last |
| C | Index für „veröffentlicht, neueste zuerst" | mittel | Last |
| D | Verwaltungsliste und Schnittstelle seitenweise laden | mittel | Last |
| E | Aktivitätsauswertung in der Datenbank zählen | mittel | Last |
| F | Beitragstext nicht bei jedem Aufruf neu rendern | mittel | Last |
| G | Proxy-Vertrauen härten (fälschbare IP) | hoch | Sicherheit |
| H | Newsletter-Anmeldung drosseln und Captcha | mittel | Sicherheit |
| I | Bild-Upload: Grenze für die Bildfläche | mittel | Sicherheit |
| J | Fehler beim Speichern protokollieren | niedrig | Fehler |
| K | Anmelde-Cookie ausdrücklich absichern | niedrig | Sicherheit |
| L | Gleichzeitiges Bewerten abfangen | niedrig | Fehler |
| M | Zwischenspeicher im Speicher begrenzen | niedrig | Betrieb |
| N | Antworten komprimieren (optional) | niedrig | Last |

Empfohlene Reihenfolge: erst C und B, dann A, dann D und E, dann F, zuletzt G bis N.

---


## 1. Rahmen und Spielregeln

## Projekt
- ASP.NET Core Razor Pages (.NET 10), EF Core mit PostgreSQL (Npgsql), Magick.NET für Bilder.
- Repo: MentalVersagen (GitHub von-Platen-IT/MentalVersagen), Branch main.
- Ausgangsstand: 80c6689. Auf dem Produktivserver läuft noch a95ad80 — deine Arbeit wird NICHT
  von dir ausgeliefert; ich deploye selbst.
- Projektordner: ~/webprojects/MentalVersagen
  - src/BlogCms.Domain, src/BlogCms.Infrastructure, src/BlogCms.Web, tests/BlogCms.Tests

## Spielregeln (bitte einhalten)
1. Kleine, thematisch getrennte Commits. Commit-Beschreibung im Stil der vorhandenen Historie, deutsch,
   mit Präfix (z. B. "perf: Aufrufzaehler gepuffert", "fix: Newsletter gedrosselt").
2. Vor jedem Commit: `cd tests/BlogCms.Tests && dotnet test -v q --nologo` — alle Tests grün.
   Die Suite hat aktuell 243 Tests; Tests dürfen ergänzt, aber nicht gelöscht oder abgeschwächt werden.
3. Build/Test im jeweiligen Unterordner starten (im Repo-Wurzelverzeichnis gibt es keine .sln).
4. Neue Migrationen: additiv und rückwärtskompatibel. Die Anwendung wendet Migrationen beim Start
   automatisch an (Program.cs, Database.MigrateAsync) — eine Migration, die beim Start scheitert,
   macht die Anwendung unstartbar. Keine Spalte ohne Default, keine Datenänderung ohne Not.
   Migration erzeugen mit:
   `cd src/BlogCms.Infrastructure && dotnet ef migrations add <Name> --startup-project ../BlogCms.Web`
5. Öffentliche Schnittstellen (Management-API) nicht brechen: bestehende Felder behalten, neue Felder
   ergänzen, neue Parameter optional mit Standardwert.
6. Doku unter docs/ aktualisieren, wenn sich Verhalten ändert (docs/12-administration.md,
   docs/03-blog-nutzen.md, docs/README.md).
7. Keine Zugriffe auf Produktionssysteme, keine echten Zugangsdaten im Code, keine Ausgabe von
   Schlüsseln/Passwörtern in Log oder Antwort.
8. Nicht anfassen: docker-compose.prod.yml (liegt nur auf dem Server), .env, den Produktiv-Datenbestand.
9. Nach jeder Aufgabe einen kurzen Bericht: was geändert, welche Tests, welche Messung.

---

## 2. Aufgabe A — Aufrufzähler puffern und gebündelt schreiben

### Ist-Zustand
Jeder Aufruf einer Beitragsseite schreibt in die Datenbank.
- Einstieg: src/BlogCms.Web/Pages/Articles/Details.cshtml.cs (Zeile ~136)
  ruft `_activity.LogArticleViewAsync(article.Id, CurrentUserIdOrNull, HttpContext.GetClientIp())`.
- Umsetzung: src/BlogCms.Infrastructure/Activity/ActivityLogService.cs, Methode LogArticleViewAsync.
  Sie macht pro Aufruf: Artikel laden (FindAsync), `article.ViewCount++`, dann einen
  ActivityLogEntries-Datensatz einfügen — alles in einem SaveChanges.
Folgen: pro Seitenaufruf ein zusätzliches SELECT, ein UPDATE und ein INSERT; Sperren auf der
Artikelzeile; die Tabelle ActivityLogEntries wächst mit jedem Aufruf. Der Zähler ist zudem nicht
atomar (Lesen-Ändern-Schreiben), gleichzeitige Aufrufe verlieren Zählungen.

### Soll-Zustand
Der Request soll NICHTS schreiben. Stattdessen:
1. Neuer Singleton-Dienst `IViewCounter` / `ViewCounter` (Infrastructure/Activity/):
   - hält die Zähler im Arbeitsspeicher, z. B. ConcurrentDictionary<Guid, long> (articleId -> Anzahl),
   - Methode `Add(Guid articleId)` und `TryDrain(out IReadOnlyDictionary<Guid,long> drained)`,
   - optional: Dedupe — derselbe Nutzer (userId, sonst Hash aus IP + User-Agent) zählt pro Artikel
     nur einmal je Zeitfenster (konfigurierbar, Standard 30 Minuten). Das spart zusätzlich Last.
2. Neuer BackgroundService `ViewCountFlushService` (Infrastructure/Activity/), Vorbild:
   src/BlogCms.Infrastructure/Newsletter/NewsletterCleanupService.cs (dort ist das Muster schon da).
   - Intervall aus Konfiguration `ViewCounts:FlushSeconds` (Standard 30).
   - Beim Lauf: Zähler leeren (TryDrain) und gesammelt schreiben:
     * Zähler atomar erhöhen, nicht lesen-ändern-schreiben:
       `await _db.Articles.Where(a => a.Id == id).ExecuteUpdateAsync(s => s.SetProperty(a => a.ViewCount, a => a.ViewCount + delta), ct)`
     * Protokolleinträge gebündelt: eine Liste von ActivityLogEntries aufbauen und in einem
       SaveChanges einfügen (oder das Protokoll je Aufruf ganz durch eine Stichprobe ersetzen —
       z. B. nur jeden n-ten Aufruf protokollieren; entscheide dich für eine Variante und begründe sie).
   - Fehler beim Flush dürfen den Dienst nicht beenden: abfangen, per ILogger protokollieren,
     Zähler beim nächsten Lauf erneut versuchen (kein stiller Verlust ohne Log).
   - Beim Herunterfahren einmal flushen: IHostApplicationLifetime / StopAsync überschreiben.
3. Registrierung in src/BlogCms.Web/Program.cs: `AddSingleton<IViewCounter, ViewCounter>()`
   und `AddHostedService<ViewCountFlushService>()`.
4. Details.cshtml.cs: Aufruf von LogArticleViewAsync durch `_viewCounter.Add(article.Id)` ersetzen.
   LogArticleViewAsync kann bleiben (für andere Aufrufer), darf aber nicht mehr im Seitenaufruf hängen.

### Bewusst akzeptiert (bitte dokumentieren)
Stürzt die Anwendung ab, gehen die Zählungen seit dem letzten Flush verloren (max. FlushSeconds).
Das ist für eine Lese-Statistik hinnehmbar. Ins docs/ schreiben.

### Fertig ist die Aufgabe, wenn
- Ein Seitenaufruf eines Beitrags im Request-Pfad KEINE Schreibabfrage mehr auslöst (nachweisen:
  SQL-Protokollierung einschalten, `dotnet run` mit Logging auf Information für
  Microsoft.EntityFrameworkCore.Database.Command, einen Beitrag aufrufen, Ausgabe zeigen).
- Ein Test belegt: N Aufrufe über ViewCounter.Add führen zu genau einem Flush mit der Summe N.
- Ein Test belegt: beim Stoppen des Dienstes wird geflusht.
- Der Zähler ist bei gleichzeitigen Aufrufen korrekt (ExecuteUpdate, nicht ++).
- Testsuite grün.

---

## 3. Aufgabe B — Suche indexfähig machen

### Ist-Zustand
src/BlogCms.Infrastructure/Content/ArticleService.cs, Methode SearchPublishedAsync (ab ca. Zeile 303):
`articles.Where(a => a.Title.ToLower().Contains(searchTerm) || (a.Excerpt != null && a.Excerpt.ToLower().Contains(searchTerm)) || a.ContentMarkdown.ToLower().Contains(searchTerm))`
In SQL wird daraus `lower("ContentMarkdown") LIKE '%begriff%'` — ein Durchlauf über alle Zeilen,
kein Index möglich, und das über eine unbeschränkte Textspalte. Mit wachsender Artikelzahl wird
die Suchseite (und jede gefilterte Liste) langsam.

### Soll-Zustand (empfohlen: PostgreSQL-Volltextsuche)
1. Migration erzeugen, die eine Volltext-Spalte und einen Index anlegt. Empfohlen ist eine
   generierte Spalte, dann braucht der Anwendungscode keine Pflege:
   ```sql
   ALTER TABLE "Articles" ADD COLUMN "SearchVector" tsvector
     GENERATED ALWAYS AS (
       to_tsvector('german'::regconfig,
         coalesce("Title",'') || ' ' || coalesce("Excerpt",'') || ' ' || coalesce("ContentMarkdown",''))
     ) STORED;
   CREATE INDEX "IX_Articles_SearchVector" ON "Articles" USING GIN ("SearchVector");
   ```
   Hinweis: `to_tsvector(regconfig, text)` ist immutable, deshalb als generierte Spalte zulässig.
   Prüfe, ob die eingesetzte Npgsql-Version `HasGeneratedTsVectorColumn` unterstützt; wenn nicht,
   die Spalte in der Migration per `migrationBuilder.Sql(...)` anlegen und im Modell als
   Shadow-Property/computed ignorieren (nur lesen).
2. Abfrage umstellen: statt „enthält" die Volltextabfrage verwenden, z. B.
   `EF.Functions.ToTsVector("german", ...)` bzw. `NpgsqlTsVector` mit
   `websearch_to_tsquery('german', @term)` und dem Operator `@@`.
   Der Suchbegriff kommt als Parameter — keine String-Verkettung.
3. Teilwort-Treffer („Versag" findet „Versagen") sind mit reiner Volltextsuche nicht garantiert.
   Wenn das gebraucht wird, zusätzlich `pg_trgm` aktivieren und für Titel/Excerpt einen
   GIN-Trigramm-Index anlegen (`CREATE EXTENSION IF NOT EXISTS pg_trgm;` +
   `USING GIN (lower("Title") gin_trgm_ops)`), dann für Titel/Excerpt ILIKE nutzen und für den
   Fließtext die Volltextsuche. Begründe im Bericht, welche Variante du gewählt hast.
4. Sortierung: optional Relevanz über `ts_rank`, sonst bleibt die bestehende Sortierung.
5. Achtung Migration: `CREATE EXTENSION` braucht Rechte. Wenn das im Produktivbetrieb nicht geht,
   den Trigramm-Teil weglassen und nur die Volltextsuche umsetzen.

### Fertig ist die Aufgabe, wenn
- `EXPLAIN (ANALYZE, BUFFERS)` für eine typische Suchabfrage keinen Seq Scan auf "Articles" mehr
  zeigt, sondern den Index. Vorher/Nachher-Ausgabe in den Bericht.
- Bestehende Suchtests (tests/BlogCms.Tests: ContentTests, ArticleFilterTests) bleiben grün,
  neue Tests für Umlaute und Mehrwort-Suchen ergänzt.
- Ein leerer oder sehr kurzer Suchbegriff verhält sich wie bisher (kein Fehler, keine Volltrefferliste).

---

## 4. Aufgabe C — Index für die Standardabfrage

### Ist-Zustand
src/BlogCms.Infrastructure/Data/Configurations/ArticleConfiguration.cs definiert nur einen
Unique-Index auf Slug (Zeile ~32) und einen Index auf CategoryId (Zeile ~45).
Praktisch jede öffentliche Abfrage filtert aber auf Status = Published und sortiert nach
PublishedAt (ArticleService.SearchPublishedAsync, FeedController, SitemapBuilder).

### Soll-Zustand
- Migration mit einem Index für genau diese Kombination. Empfohlen als partieller Index:
  `CREATE INDEX "IX_Articles_Published" ON "Articles" ("PublishedAt" DESC)
   WHERE "Status" = <Wert für Published> AND "PublishedAt" IS NOT NULL;`
  In EF Core: `builder.HasIndex(a => a.PublishedAt).HasFilter("\"Status\" = 2 AND \"PublishedAt\" IS NOT NULL");`
  (den Zahlenwert für Published bitte aus dem Enum ArticleStatus ableiten und im Kommentar nennen).
- Auch in der Konfigurationsklasse dokumentieren, warum der Index existiert.

### Fertig ist die Aufgabe, wenn
- EXPLAIN für die Startseiten-Abfrage den Index nutzt (Vorher/Nachher in den Bericht).
- Migration ist additiv, die Anwendung startet mit ihr (Auto-Migration) fehlerfrei.

---

## 5. Aufgabe D — Verwaltungsliste und Schnittstelle seitenweise laden

### Ist-Zustand
- src/BlogCms.Infrastructure/Content/ArticleService.cs, GetForManagementAsync (Zeile ~451):
  lädt mit Include(Author, Category, MediaAssets) ALLE Artikel, sortiert nach UpdatedAt, ohne Skip/Take.
- Aufrufer: src/BlogCms.Web/Pages/Admin/Articles/Index.cshtml.cs (~58) und
  src/BlogCms.Web/Controllers/ManagementArticlesController.cs (~90-97). Der Controller holt die
  komplette Liste und blättert erst im Speicher — die Schnittstellen-Blätterung ist damit nur kosmetisch.

### Soll-Zustand
1. GetForManagementAsync bekommt `int page, int pageSize` und liefert
   `(IReadOnlyList<Article> Items, int TotalCount)`; intern CountAsync + Skip/Take, Sortierung bleibt.
2. Admin-Seite nutzt die Server-Blätterung (Seitennummer aus dem Query-String, Seitengröße wie gehabt).
3. ManagementArticlesController nutzt die neue Signatur und gibt zusätzlich `total` zurück.
   Bestehende Parameter/Felder bleiben erhalten; page/pageSize sind optional mit Standardwerten
   (z. B. page=1, pageSize=20, Obergrenze z. B. 100).
4. tests/BlogCms.Tests/ManagementArticlesControllerTests.cs anpassen und um einen Test ergänzen,
   der belegt, dass bei pageSize=5 höchstens 5 Elemente zurückkommen und total die Gesamtzahl ist.

### Fertig ist die Aufgabe, wenn
- Bei 500 Artikeln lädt ein Seitenaufruf nicht mehr alle 500 (im SQL-Log sichtbar: LIMIT/OFFSET).
- Die Schnittstelle antwortet unverändert für Aufrufe ohne die neuen Parameter.
- Tests grün.

---

## 6. Aufgabe E — Aktivitätsauswertung in der Datenbank zählen

### Ist-Zustand
src/BlogCms.Infrastructure/Activity/ActivityLogService.cs:
- GetOverviewAsync (~72-76) und GetArticleViewHistoryAsync (~157-163) laden alle Zeilen des
  Zeitraums in den Speicher (Select(...).ToListAsync) und gruppieren/zählen dann mit LINQ.
Die Tabelle wächst mit jedem Aufruf (siehe Aufgabe A). Standardzeitraum 30 Tage.

### Soll-Zustand
- Gruppieren und Zählen in SQL erledigen (GroupBy + Count/Sum als Projektion, nur die Aggregate
  materialisieren). Keine vollständige Zeilenliste mehr laden.
- Wenn nach Aufgabe A das Protokoll nicht mehr je Aufruf geschrieben wird, prüfen, ob die
  Auswertung weiterhin das liefert, was die Admin-Seite anzeigt (Admin/Activity/Index).

### Fertig ist die Aufgabe, wenn
- Die Abfrage lädt nur noch Aggregate (im SQL-Log sichtbar: GROUP BY, keine große Ergebnismenge).
- Die Anzeige unter /Admin/Activity zeigt dieselben Zahlen wie vorher (Stichprobe vergleichen).
- Tests grün (ActivityLogTests).

---

## 7. Aufgabe F — Beitragstext nicht bei jedem Aufruf neu rendern

### Ist-Zustand
src/BlogCms.Web/Pages/Articles/Details.cshtml.cs (Zeile ~155) ruft bei JEDEM Aufruf
`_markdownRenderer.ToSafeHtml(article.ContentMarkdown)` auf — Markdig-Parsen plus HtmlSanitizer,
CPU-Arbeit im Request, obwohl das Ergebnis sich nur ändert, wenn der Beitrag geändert wird.

### Soll-Zustand
- Ergebnis zwischenspeichern, Schlüssel enthält die Version:
  `article-html:{articleId}:{UpdatedAt.Ticks}` mit absoluter Ablauffrist (z. B. 1 Stunde),
  über den vorhandenen IMemoryCache.
- Beim Ändern/Löschen eines Beitrags (ArticleService.UpdateAsync/SoftDeleteAsync bzw.
  ArticlePostingService) den Eintrag entfernen — oder sich darauf verlassen, dass der neue
  Schlüssel (neues UpdatedAt) den alten Eintrag nicht mehr trifft; dann zusätzlich einen
  Aufräummechanismus für alte Schlüssel vorsehen.
- Achtung: Der Zwischenspeicher ist prozesslokal. Bei mehreren Instanzen ist das in Ordnung
  (jede rendert einmal), aber im Kommentar festhalten.

### Fertig ist die Aufgabe, wenn
- Zwei Aufrufe derselben Beitragsseite rendern nur einmal (Nachweis über einen Zähler im Renderer
  oder eine Logzeile).
- Nach einer Bearbeitung zeigt die Seite den neuen Text (Test).
- Tests grün.

---

## 8. Aufgabe G — Proxy-Vertrauen härten (fälschbare IP)

### Ist-Zustand (bitte nachvollziehen)
- src/BlogCms.Web/Program.cs (~355-377): UseForwardedHeaders mit
  `forwardedOptions.KnownNetworks.Clear(); forwardedOptions.KnownProxies.Clear();`
  danach werden nur die in SiteOptions.KnownProxies konfigurierten Adressen hinzugefügt.
- src/BlogCms.Web/Configuration/SiteOptions.cs: `UseForwardedHeaders = true` (Standard),
  `KnownProxies = Array.Empty<string>()` (Standard leer).
- Wirkung: Ist KnownProxies leer, werden die Proxy-Header ohne Prüfung übernommen. Der
  vorgeschaltete nginx hängt X-Forwarded-For an (proxy_add_x_forwarded_for), statt ihn zu ersetzen.
  Ein Besucher kann daher eine beliebige IP mitschicken; die Anwendung übernimmt sie als
  RemoteIpAddress. Davon hängen ab: die Drosseln für Registrierung, Kontaktformular und
  Passwort-Reset (TryAcquire(HttpContext.Connection.RemoteIpAddress)) sowie das Rate-Limit der
  Management-API (Program.cs ~282). Folge: Drosselung pro erfundener Adresse umgehbar, falsche IP
  im Aktivitätsprotokoll.

### Soll-Zustand (Code-Teil; die Server-Konfiguration übernehme ich selbst)
1. Fail-loud statt fail-silent: Beim Start eine deutliche Warnung protokollieren, wenn
   UseForwardedHeaders aktiv ist und KnownProxies leer ist — mit dem Hinweis, dass ohne
   Konfiguration jedem Proxy vertraut wird und die IP-Drosseln umgehbar sind. Formulierung z. B.:
   "Site:KnownProxies ist leer, aber UseForwardedHeaders ist aktiv — es wird jedem Proxy vertraut.
    Die IP-Drosseln sind damit umgehbar. Bitte Site__KnownProxies setzen."
2. Diese Warnung als Test absichern (SiteOptionsTests oder ein neuer Test).
3. In docs/ (z. B. docs/08-oeffentliche-basis-url.md) dokumentieren:
   - welcher Wert gesetzt werden muss (Site__KnownProxies, kommagetrennte Proxy-IPs),
   - dass im Webserver X-Forwarded-For mit $remote_addr überschrieben werden sollte statt angehängt,
   - was ohne Konfiguration passiert.
4. Optional, aber erwünscht: eine Hilfsmethode, die die Client-IP nur dann aus den Headern liest,
   wenn die Verbindung von einem vertrauenswürdigen Proxy kommt — statt den Rohheader
   ungeprüft auszuwerten (siehe src/BlogCms.Web/Extensions/HttpContextExtensions.cs, GetClientIp).

### Fertig ist die Aufgabe, wenn
- Beim Start ohne KnownProxies erscheint die Warnung im Log (Ausgabe zeigen).
- Die Doku nennt den Konfigurationsschlüssel und die nginx-Änderung.
- Tests grün.

---

## 9. Aufgabe H — Newsletter-Anmeldung drosseln und Captcha

### Ist-Zustand
src/BlogCms.Web/Pages/Newsletter/Subscribe.cshtml.cs: OnPostAsync prüft nur ModelState und ruft
dann sofort SubscribeAsync und den Mailversand auf. Keine Drosselung, kein Captcha, kein Honeypot.
Registrierung, Kontaktformular und Passwort-Reset haben all das bereits.
Folge: Der Endpunkt ist offen — Bestätigungsmails lassen sich massenhaft an fremde Adressen auslösen.

### Soll-Zustand
1. Neue Klasse NewsletterThrottle analog zu src/BlogCms.Web/Security/ContactThrottle.cs
   (IMemoryCache, Fenster 1 Minute, z. B. 3 Versuche pro IP). Schnittstelle INewsletterThrottle,
   Registrierung in Program.cs neben den anderen Drosseln.
2. In OnPostAsync: zuerst TryAcquire(HttpContext.Connection.RemoteIpAddress?.ToString());
   bei Überschreitung dieselbe neutrale Meldung wie bei Erfolg (nicht verraten, ob gedrosselt wurde).
3. Captcha wie im Kontaktformular (src/BlogCms.Web/Pages/Kontakt.cshtml.cs: ICaptchaService,
   IssueCaptcha/ValidateCaptcha, Token-Feld). Honeypot-Feld zusätzlich, wenn im Kontakt vorhanden.
4. tests/BlogCms.Tests/NewsletterTests.cs um Tests ergänzen: Drosselung greift, Captcha falsch
   wird abgewiesen, gültige Anmeldung funktioniert weiterhin.

### Fertig ist die Aufgabe, wenn
- Mehrfaches Absenden von derselben IP wird nach dem Limit abgewiesen (Test + manueller Nachweis).
- Ohne gültiges Captcha wird nichts versendet.
- Tests grün.

---

## 10. Aufgabe I — Bild-Upload: Grenze für die Bildfläche

### Ist-Zustand
src/BlogCms.Infrastructure/Media/ImageProcessor.cs, Process(): `new MagickImage(input)` entpackt das
Bild vollständig, erst danach werden Width/Height geprüft und verkleinert.
src/BlogCms.Infrastructure/Media/MediaOptions.cs begrenzt nur die komprimierten Bytes
(ArticleMaxBytes 10 MB, CommentMaxBytes 4 MB).
Folge: Ein kleines Bild mit extrem vielen Bildpunkten kann beim Entpacken den Speicher sprengen.

### Soll-Zustand
1. MediaOptions um `MaxPixels` ergänzen (z. B. 50_000_000 Bildpunkte, konfigurierbar).
2. In Process(): zuerst nur die Kopfdaten lesen (`using var probe = new MagickImage();
   probe.Ping(input)`), Width*Height gegen MaxPixels prüfen und bei Überschreitung ablehnen
   (Rückgabe wie bei nicht erlaubtem Format), erst danach vollständig laden.
   Achtung: Nach Ping den Stream zurücksetzen (input.Position = 0), sonst ist er verbraucht.
3. Zusätzlich MagickNET-Ressourcengrenzen setzen (MagickNET.SetResourceLimits) — Speicher und
   Bildfläche begrenzen, damit auch ein unerwartetes Bild nicht die ganze Maschine belegt.
4. tests/BlogCms.Tests/MagickImageProcessorTests.cs und MediaUploadLimitTests.cs erweitern:
   ein Bild mit kleiner Dateigröße, aber zu vielen Bildpunkten wird abgelehnt.

### Fertig ist die Aufgabe, wenn
- Ein konstruiertes Bild über der Pixelgrenze wird abgelehnt, ohne dass der Prozess Speicher frisst.
- Erlaubte Bilder werden unverändert verarbeitet (Tests grün).

---

## 11. Aufgaben J bis N (kleinere Punkte)

- src/BlogCms.Infrastructure/Content/ArticlePostingService.cs: die catch-Blöcke (ca. 116-121,
  186-191, 212-215) geben nur eine Meldung zurück, protokollieren aber nichts — in der Datei kommt
  kein ILogger vor. Ergänze ILogger<ArticlePostingService> und `_logger.LogError(ex, ...)`.
  Die Meldung an den Autor bleibt unverändert (keine technischen Details nach außen).
- Ebenso src/BlogCms.Infrastructure/Membership/StripeMembershipService.cs (~101-104,
  `catch (Exception) { return null; }`): Fehler protokollieren, Rückgabeverhalten behalten.

## Aufgabe K: Anmelde-Cookie ausdrücklich absichern
- src/BlogCms.Web/Program.cs (~100-107) setzt LoginPath/LogoutPath/AccessDeniedPath, aber keine
  Sicherheitsmerkmale. Ergänze:
  `options.Cookie.HttpOnly = true; options.Cookie.SameSite = SameSiteMode.Lax;
   options.Cookie.SecurePolicy = CookieSecurePolicy.Always;`
- Achtung lokale Entwicklung über HTTP: Wenn das stört, den Wert über die Konfiguration steuern
  (z. B. Site:CookieSecure, Standard true, in Development false) und das dokumentieren.

## Aufgabe L: Gleichzeitiges Bewerten abfangen
- src/BlogCms.Infrastructure/Ratings/RatingService.cs (~88-119) prüft erst mit FirstOrDefault,
  ob eine Bewertung existiert, und fügt dann ein. Der Unique-Index verhindert Duplikate, aber ein
  gleichzeitiger zweiter Aufruf erzeugt eine DbUpdateException (500).
  Fange DbUpdateException ab und behandle den Fall idempotent (vorhandene Bewertung laden und
  aktualisieren). Test: zwei Bewertungen desselben Nutzers hintereinander erzeugen keinen Fehler.

## Aufgabe M: Zwischenspeicher im Speicher begrenzen
- src/BlogCms.Web/Program.cs (~50) `AddMemoryCache()` ohne Grenzen. Setze eine Obergrenze
  (`new MemoryCacheOptions { SizeLimit = ... }`) und versehe die Einträge mit Size
  (oEmbed-Cache in OEmbedService.cs, Sitemap-Cache, Drossel-Schlüssel). Sonst wächst der
  Speicher mit jeder neuen zwischengespeicherten URL unbegrenzt.

## Aufgabe N (optional): Antworten komprimieren
- In Program.cs fehlen AddResponseCompression/UseResponseCompression (und ggf. Output-Caching für
  anonyme Listen-/Detailseiten). Ergänzen und mit curl gegenprüfen
  (`curl -H 'Accept-Encoding: br,gzip' -sI https://... | grep -i content-encoding`).

---

## 12. Reihenfolge und Bericht

1. C (Index) und B (Suche) — größter Effekt auf die Ladezeiten.
2. A (Aufrufzähler) — beseitigt die Schreiblast pro Seitenaufruf.
3. D (Blättern) und E (Auswertung in SQL).
4. F (Rendering zwischenspeichern).
5. Sicherheit und Kleinkram: G, H, I, J, K, L, M, N.

## Was am Ende im Bericht stehen soll
- Tests: Anzahl vorher/nachher, alles grün (Befehl und Ausgabe).
- Migrationen: Dateinamen und was sie ändern.
- Messungen (mit Vorher/Nachher):
  * SQL-Abfragen pro Beitragsaufruf (Aufgabe A),
  * EXPLAIN für Suche (B) und Startseiten-Abfrage (C),
  * LIMIT/OFFSET im Log für die Verwaltungsliste (D).
- Geänderte/neue Doku-Dateien.
- Alles, was du bewusst NICHT gemacht hast, mit Begründung.

## Nicht anfassen
- docker-compose.prod.yml, .env, Produktivdaten, keine Deploys.
- Keine bestehenden API-Felder entfernen, keine Tests löschen oder abschwächen.

---

## Hinweise zur Umsetzung

- **G** wirkt erst vollständig, wenn auf dem Server `Site__KnownProxies` gesetzt und im nginx
  `X-Forwarded-For` auf `$remote_addr` umgestellt ist. Der Code-Teil (Startwarnung, Doku) ist
  trotzdem sinnvoll — er verhindert, dass die Einstellung künftig still vergessen wird.
- Die Punkte **G** und **H** sind im Code belegt, aber **nicht live durchgespielt** (das hätte echte
  Mails bzw. Konten erzeugt). Für beide gilt: erst ein Test, dann „erledigt".
- **Migrationen** wendet die Anwendung beim Start automatisch an. Sie müssen additiv und
  rückwärtskompatibel sein, sonst startet die Anwendung nicht mehr.
