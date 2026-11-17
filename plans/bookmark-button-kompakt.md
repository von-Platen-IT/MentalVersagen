# Plan: Bookmark-Button kompakt in die Filterzeile integrieren

## 1. Ziel

Der Button **„Diese Auswahl als Lesezeichen speichern“** auf der Startseite wird:

1. zu einem **kleinen Icon-Button**,
2. in dieselbe Zeile wie Hashtag-Suche, Kategorie und Sortierung verschoben,
3. mit einem **aussagekräftigen Lesezeichen-Icon** statt Text,
4. mit der Funktionserklärung als **Hover-Text** (`title`) und `aria-label`.

---

## 2. Ist-Zustand

- [`Index.cshtml`](src/BlogCms.Web/Pages/Index.cshtml:115) rendert den Button in
  einem eigenen `<div class="mv-bookmark">` **unter** den Filter-Chips.
- Der Button enthält den langen Text „Diese Auswahl als Lesezeichen speichern“.
- [`site.js`](src/BlogCms.Web/wwwroot/js/site.js:585) kopiert die URL und
  überschreibt den Button-Text nicht, zeigt aber einen separaten Hinweis.
- [`site.css`](src/BlogCms.Web/wwwroot/css/site.css) stylt `.mv-bookmark` als
  eigene Zeile mit `margin-top`.

---

## 3. Umsetzung

### 3.1 Markup (`Index.cshtml`)

- Den Bookmark-Button aus dem separaten Block entfernen.
- Innerhalb von `hero-tools` als viertes Element einfügen:

```html
<div class="mv-bookmark">
    <button type="button" class="mv-bookmark__button" data-bookmark-url
            title="Diese Auswahl als Lesezeichen speichern"
            aria-label="Diese Auswahl als Lesezeichen speichern">
        <svg viewBox="0 0 24 24" width="18" height="18" fill="none"
             stroke="currentColor" stroke-width="1.8"
             stroke-linecap="round" stroke-linejoin="round"
             aria-hidden="true" focusable="false">
            <path d="M6 3h12a1 1 0 0 1 1 1v17l-7-4-7 4V4a1 1 0 0 1 1-1z" />
        </svg>
    </button>
    <span class="visually-hidden" data-bookmark-hint aria-live="polite"></span>
</div>
```

- Der Hinweis ist nur für Screenreader sichtbar; der sichtbare Hover-Text
  kommt über `title`.

### 3.2 JavaScript (`site.js`)

- Beim Klick weiterhin die aktuelle URL kopieren.
- Statt den Button-Text zu ändern:
  - `title` und `aria-label` kurz auf „Link kopiert – jetzt als Lesezeichen
    speichern“ setzen,
  - den `data-bookmark-hint`-Text für Screenreader setzen,
  - nach 2,5 Sekunden den ursprünglichen `title` wiederherstellen.

### 3.3 CSS (`site.css`)

- `.mv-bookmark` wird zu einem kompakten Inline-Element in der Filterzeile:
  `display: inline-flex; align-items: center; margin-top: 0;`
- `.mv-bookmark__button`:
  - quadratisch, gleiche Höhe wie die Selects,
  - dezenter Rahmen, Hover/Fokus mit rotem Akzent,
  - Icon erbt `currentColor`.
- Auf Mobilgeräten bleibt der Button in der Filterzeile bzw. bricht sauber um.

### 3.4 Dokumentation

- [`docs/03-blog-nutzen.md`](docs/03-blog-nutzen.md): Beschreibung von
  „Button mit Text“ auf „Lesezeichen-Icon mit Hover-Text“ anpassen.

---

## 4. Verifikation

- Build und Testsuite bleiben grün.
- Smoke-Test: Startseite 200; HTML enthält `data-bookmark-url` innerhalb von
  `hero-tools`; CSS/JS werden ausgeliefert.
- Manuell: Hover zeigt den Erklärungstext; Klick kopiert die URL und zeigt
  kurz „Link kopiert“.

---

## 5. Risiken

- Keine Backend-Änderung, keine Migration.
- Der Button bleibt ohne JavaScript sichtbar, hat dann aber keine Funktion
  (wie bisher).
