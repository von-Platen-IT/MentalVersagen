# UI-Verbesserungen nach Nutzertest

Fünf Punkte aus dem UI-Test, geplant unter Berücksichtigung von Layout und
Benutzerfreundlichkeit.

## 1. Bookmark-Hover präzisieren

**Problem:** Der Hover-Text „Diese Auswahl als Lesezeichen speichern" beschreibt
nicht, was tatsächlich passiert: Der Button kopiert die aktuelle Filter-URL in
die Zwischenablage.

**Änderungen:**
- [`Index.cshtml`](../src/BlogCms.Web/Pages/Index.cshtml): `title` und
  `aria-label` → **„Bookmark in die Zwischenablage kopieren"**.
- [`site.js`](../src/BlogCms.Web/wwwroot/js/site.js): Fallback-Text angleichen;
  Erfolgs-Feedback → „Bookmark in die Zwischenablage kopiert." und
  Screenreader-Hinweis „Bookmark kopiert.".
- [`docs/03-blog-nutzen.md`](../docs/03-blog-nutzen.md): Formulierung ergänzen.

## 2. `/Admin/Categories` — Tabelle ganz sichtbar

**Problem:** Tabelle (7 Spalten) und Anlegeformular teilen sich eine Zeile
(`col-lg-7` / `col-lg-5`). Die Tabelle wird dadurch eingeengt.

**Änderungen:**
- Tabelle über die volle Breite (`table-responsive`, keine Spaltenaufteilung).
- Anlegeformular **unter** die Tabelle in eine einklappbare `<details>`-Karte
  (`mv-case`) verschieben; standardmäßig geschlossen, damit die Tabelle im
  Fokus bleibt.
- Aktionen-Spalte `text-nowrap` beibehalten.

## 3. Linklisten-Layout angleichen

**Problem:** Gleiche Enge wie bei Kategorien; zusätzlich Tippfehler im Untertitel
(„Linklisten (Linklisten)") und doppelte Button-Klassen.

**Änderungen:**
- Tabelle volle Breite in `table-responsive`.
- Anlegeformular unter die Tabelle in eine einklappbare `<details>`-Karte.
- Untertitel korrigieren („Redaktionelle Linklisten verwalten.").
- `btn btn-sm btn btn-primary` → `btn btn-sm btn-primary`.
- Leerzustand bleibt sichtbar.

## 4. Premium-Einstellungen im Admin bearbeitbar

**Ziel:** Die Paywall-relevanten Werte sollen ohne Redeploy unter
`/Admin/Settings` änderbar sein.

**Entscheidung:** Bearbeitbar werden
- **Premium-Teaser-Verzögerung** (`TeaserDelayDays`, Standard 7)
- **Kulanzfrist** (`GracePeriodDays`, Standard 3)

`Membership:Enabled` bleibt bewusst ein Deployment-Schalter (`.env`), weil sehr
viele Stellen ihn synchron lesen; ein Laufzeit-Toggle wäre ein deutlich größerer
Umbau. Wird im Plan dokumentiert.

**Umsetzung:**
1. Neu: `MembershipRuntimeSettings` (Singleton) mit `TeaserDelayDays` und
   `GracePeriodDays`, initialisiert aus `MembershipOptions`.
2. `SettingKeys` erweitern: `Membership:TeaserDelayDays`,
   `Membership:GracePeriodDays` (Default aus `MembershipOptions`, Clamp 0–365).
3. `ISettingsService` erweitern:
   - `Task<(int TeaserDelayDays, int GracePeriodDays)> GetMembershipSettingsAsync()`
   - `Task SetMembershipSettingsAsync(int teaser, int grace)`
   - Beim Setzen zusätzlich `MembershipRuntimeSettings` aktualisieren.
4. Beim Start (nach `app.Build()`) einmalig die gespeicherten Werte laden und
   in den Singleton schreiben.
5. [`MembershipService`](../src/BlogCms.Infrastructure/Membership/MembershipService.cs)
   nutzt für `TeaserDelayDays`/`GracePeriodDays` den Singleton statt
   `MembershipOptions`.
6. [`Admin/Settings/Index.cshtml`](../src/BlogCms.Web/Pages/Admin/Settings/Index.cshtml)
   um zwei Zahlenfelder mit Info-Tooltips erweitern; `Index.cshtml.cs` speichert
   beide Werte.
7. Tests: Round-Trip der neuen Settings, Clamping, MembershipService nutzt
   Laufzeitwerte.
8. Doku: [`docs/12-administration.md`](../docs/12-administration.md) und
   [`RUNNING.md`](../RUNNING.md).

## 5. „Unterstützer" nur bei aktiver Bezahlfunktion

**Problem:** Der Menüeintrag hängt nur an `Features:MonetizationEnabled`, nicht
an der eigentlichen Bezahlfunktion `Membership:Enabled`.

**Änderungen:**
- [`_Layout.cshtml`](../src/BlogCms.Web/Pages/Shared/_Layout.cshtml):
  Bedingung → `FeatureConfig.Value.MonetizationEnabled &&
  MembershipOptionsAccessor.Value.Enabled`.
- [`Index.cshtml`](../src/BlogCms.Web/Pages/Index.cshtml): „Mitglied werden"-CTA
  aus Konsistenzgründen mit derselben Bedingung versehen.
- Doku-Hinweis in [`docs/12-administration.md`](../docs/12-administration.md).

## Abschluss

- `dotnet build` und komplette Testsuite grün.
- Doku aktualisiert.
- Kleine, deutsche Commits pro Thema.
