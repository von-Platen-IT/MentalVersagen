# Plan: Create-Seite benutzerfreundlich neu gestalten

## 1. Ziel

`/Admin/Articles/Create` wird zum **Hauptarbeitsplatz** für Autoren. Die Seite
soll:

1. **Logisch von oben nach unten** aufgebaut sein:
   - Zuerst die Kernfelder: **Titel** und **Beitragstext**.
   - Danach **Multimedia**: Titelbild, Galerie, Video.
   - Danach die **Einstellungen**: Kategorie, Zugriffsstufe, Ursprung, Status,
     Planung, Tags, Hashtags, Slug.
2. **Erklärende Info-Icons** mit Hover-/Fokus-Tooltip an jedem
   Einstellungsfeld.
3. Eine **Live-Vorschau ohne Server-Roundtrip**, die direkt im Browser aus den
   aktuellen Eingaben erzeugt wird.
4. Eine insgesamt ruhigere, klarere und barrierearme Bedienung.

Die Änderungen gelten für Create **und** Edit, da beide das gemeinsame Partial
`_ArticleForm.cshtml` verwenden.

---

## 2. Ist-Zustand

| Bereich | Datei | Ist |
|---|---|---|
| Formular | [`_ArticleForm.cshtml`](src/BlogCms.Web/Pages/Admin/Articles/_ArticleForm.cshtml) | Reihenfolge: Basisdaten → Einordnung → Tags/Hashtags → Inhalt → Galerie → Titelbild/Video |
| Create-Seite | [`Create.cshtml`](src/BlogCms.Web/Pages/Admin/Articles/Create.cshtml) | Rendert nur das Partial + Aktionsbuttons |
| Edit-Seite | [`Edit.cshtml`](src/BlogCms.Web/Pages/Admin/Articles/Edit.cshtml) | Rendert Partial + Bilderverwaltung |
| Editor | [`markdown-editor.js`](src/BlogCms.Web/wwwroot/js/markdown-editor.js) | EasyMDE; Vorschau per **Server-Roundtrip** `/api/markdown/preview` |
| Preview-API | [`MarkdownController.cs`](src/BlogCms.Web/Controllers/MarkdownController.cs) | Einziger Zweck: Server-Vorschau |
| Styles | [`article-create.css`](src/BlogCms.Web/wwwroot/css/article-create.css) | Sektionen, helle Felder; keine Info-Tooltips, keine Preview-Karte |

---

## 3. Neue Seitenstruktur

### 3.1 Sektion 1 — „Beitrag"

Ganz oben, ohne Ablenkung:

1. **Titel** (Pflicht, großes Eingabefeld, Fokus beim Laden).
2. **Kurzbeschreibung / Teaser** (mehrzeilig, Zeichenzähler).
3. **Inhalt (Markdown)** mit EasyMDE.

Der Markdown-Editor bleibt das dominierende Element. Die Vorschau ist direkt
daneben/darunter erreichbar.

### 3.2 Sektion 2 — „Medien"

1. **Titelbild-URL** (extern).
2. **Titelbild hochladen** (Datei).
3. **Bildergalerie** (Upload + Thumbnails, Klick fügt Markdown ein).
4. **Video-URL** (YouTube, Vimeo, X, TikTok).

Hinweis: Ein Titelbild ist beim Veröffentlichen Pflicht; die Sektion erklärt
die drei möglichen Quellen.

### 3.3 Sektion 3 — „Einstellungen"

In einem aufgeräumten Raster:

1. **Kategorie**
2. **Zugriffsstufe**
3. **Ursprung**
4. **Status**
5. **Geplante Veröffentlichung**
6. **Tags**
7. **Hashtags**
8. **Slug** (optional, mit Hinweis auf stabile URLs)

Die Sektion ist standardmäßig geöffnet, kann aber auf kleinen Bildschirmen
eingeklappt werden (`<details>` mit `open`).

### 3.4 Aktionsleiste

Bleibt am Ende, wird aber **sticky** am unteren Rand eingeblendet, solange das
Formular im Viewport ist:

- **Sofort veröffentlichen** (primär)
- **Als Entwurf speichern**
- **Vorschau umschalten**
- **Abbrechen**

---

## 4. Info-Icons mit Tooltip

### 4.1 Partial `_InfoTooltip.cshtml`

Neue Datei `src/BlogCms.Web/Pages/Shared/_InfoTooltip.cshtml`:

```html
@model string
<span class="mv-info" tabindex="0" role="note" aria-label="@Model">
    <span class="mv-info__icon" aria-hidden="true">i</span>
    <span class="mv-info__bubble" role="tooltip">@Model</span>
</span>
```

- Erscheint per CSS bei `:hover` und `:focus-visible`.
- `aria-label` und `role="tooltip"` für Screenreader.
- Kein JavaScript nötig.
- Auf Touch-Geräten öffnet der Fokus (Tap) den Tooltip.

### 4.2 Verwendung

Neben jedem Einstellungs-Label:

```html
<label asp-for="CategoryId" class="form-label">
    Kategorie
    <partial name="_InfoTooltip" model="@("...")" />
</label>
```

### 4.3 Texte (Auszug)

| Feld | Tooltip |
|---|---|
| Kategorie | „Themengebiet des Beitrags. Ohne Auswahl wird der Beitrag unter ‚undefined‘ einsortiert.“ |
| Zugriffsstufe | „Public = alle, Registered = nur angemeldete Benutzer, Premium = Mitglieder oder Admins.“ |
| Ursprung | „Wer den Beitrag erstellt hat: Mensch, KI oder Hybrid. Erscheint als Icon in Listen.“ |
| Status | „Entwurf = unsichtbar, Geplant = automatische Veröffentlichung, Veröffentlicht = öffentlich, Archiviert = ausgeblendet.“ |
| Geplante Veröffentlichung | „Nur bei Status ‚Geplant‘. Muss in der Zukunft liegen.“ |
| Tags | „Freie Schlagwörter für die Filterung, kommagetrennt.“ |
| Hashtags | „Themen-Tags für die Startseiten-Suche, mit oder ohne #.“ |
| Slug | „URL-Abschnitt. Leer = automatisch aus dem Titel. Bestehende URLs bleiben stabil.“ |
| Titelbild | „Externe URL, Upload oder ein Bild aus der Galerie. Beim Veröffentlichen Pflicht.“ |
| Video | „YouTube, Vimeo, X oder TikTok. Wird als sicherer Player eingebettet.“ |

---

## 5. Live-Vorschau ohne Server-Roundtrip

### 5.1 Markdown-Vorschau

- Die bestehende `previewRender`-Funktion in `markdown-editor.js` wird auf die
  **eingebaute clientseitige Vorschau** von EasyMDE/marked umgestellt.
- Der Server-Aufruf `/api/markdown/preview` entfällt.
- Optional: eine leichte clientseitige Bereinigung (`sanitizerFunction`), die
  `<script>` und Event-Handler entfernt. Der endgültige öffentliche Output wird
  weiterhin serverseitig mit HtmlSanitizer bereinigt.

### 5.2 Zusätzliche „Beitragsvorschau"-Karte

Unter dem Editor (oder per Button einblendbar) eine Karte, die aussieht wie die
öffentliche Artikelkarte:

- **Titel** (live aus dem Titelfeld)
- **Kategorie-Badge** (Name + Farbe, live aus der Auswahl)
- **Ursprungs-Icon** (live aus der Auswahl)
- **Titelbild** (live aus URL oder Galerie)
- **Kurzbeschreibung**
- **Gerenderter Markdown-Inhalt** (clientseitig)

Die Karte wird bei jeder Eingabe aktualisiert (entprellt, z. B. 150 ms) und
zeigt einen Platzhalter, solange Titel/Inhalt leer sind.

### 5.3 Umsetzung

- Neues `data-live-preview`-Element im Formular.
- In `markdown-editor.js`:
  - `updatePreview()` liest Titel, Excerpt, Kategorie, Ursprung, Titelbild und
    Markdown.
  - `marked.parse()` rendert den Markdown clientseitig.
  - `requestAnimationFrame`/Timeout entprellt die Aktualisierung.
- Kein Fetch, kein Server-Roundtrip.

---

## 6. CSS und Layout

In [`article-create.css`](src/BlogCms.Web/wwwroot/css/article-create.css):

- `.mv-create__section` mit klarer Nummerierung/Überschrift.
- `.mv-info`, `.mv-info__icon`, `.mv-info__bubble` für Tooltips.
- `.mv-create__preview` für die Vorschaukarte (Papier-Optik, Kategorie-Rahmen).
- Sticky Actionbar `.mv-create__actions--sticky`.
- Responsive: einspaltig auf Mobil, zweispaltig ab Tablet.
- Fokus-Stile für Tastaturbedienung.

---

## 7. Barrierefreiheit und Ergonomie

- Alle Info-Icons sind per Tastatur erreichbar (`tabindex="0"`).
- Tooltips erscheinen bei `:focus-visible`, nicht nur bei Hover.
- Labels bleiben mit den Feldern verknüpft (`asp-for`).
- Fehlermeldungen bleiben feldbezogen.
- Die Vorschau ist `aria-live="polite"`, damit Screenreader Änderungen
  ankündigen.
- Autofokus auf das Titelfeld beim Laden.
- `Strg+S` speichert als Entwurf (progressive Enhancement).

---

## 8. Aufräumen

- `MarkdownController` und die Route `/api/markdown/preview` entfernen, sobald
  die clientseitige Vorschau aktiv ist (einziger Verwender entfällt).
- Den Server-Roundtrip-Code aus `markdown-editor.js` entfernen.
- Die Doku ([`docs/13-autoren-handbuch.md`](docs/13-autoren-handbuch.md))
  an die neue Reihenfolge und die Live-Vorschau anpassen.

---

## 9. Tests und Verifikation

- Bestehende Testsuite bleibt grün (keine Backend-Änderung an der
  Artikel-Persistenz).
- Manueller Smoke-Test:
  - Create-Seite lädt, Titelfeld hat Fokus.
  - Info-Icons zeigen Tooltips bei Hover und Tastaturfokus.
  - Markdown-Vorschau aktualisiert sich ohne Netzwerkaufruf.
  - Beitragsvorschau zeigt Titel, Kategorie, Ursprung, Bild und Inhalt.
  - Speichern/Veröffentlichen funktioniert unverändert.
  - Edit-Seite zeigt dieselbe Struktur.

---

## 10. Risiken und Entscheidungen

- **Clientseitige Vorschau vs. Server-Renderer:** Die Vorschau kann minimal vom
  endgültigen Output abweichen (andere Markdown-Implementierung). Das ist für
  eine Live-Vorschau akzeptabel; der veröffentlichte Text wird weiterhin
  serverseitig gerendert und bereinigt.
- **Sicherheit:** Die Vorschau ist nur im Admin-Bereich sichtbar. Eine leichte
  clientseitige Bereinigung verhindert die Ausführung von `<script>`.
- **Gemeinsames Partial:** Die neue Reihenfolge gilt auch für Edit. Das ist
  gewünscht (konsistente Bedienung).
- **Keine Datenmodell-Änderung:** Es sind keine Migrationen nötig.
