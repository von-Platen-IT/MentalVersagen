# 03 — Medien-Upload und Video-Embedding

Referenzierte Entitäten aus `DataSchema.md`: `MediaAsset`, `VideoEmbed`.

## Teil A — Bild-Upload

Fachliche Referenz: [`FeatureFix1.MD`](FeatureFix1.MD) (Regeln BR-022, BR-050 bis BR-055).

### Funktionale Anforderungen
- **Titelbild (BR-022):** Jeder Beitrag besitzt ein Titelbild — entweder als externe URL
  (`Article.TitleImageUrl`) oder als hochgeladenes, verwaltetes Bild (`MediaAsset`). Bei
  Upload ohne externe URL dient das erste Artikel-Medien-Asset als Titelbild.
- **Externe Bilder (BR-050/052):** Bilder können alternativ per externer URL eingebunden
  werden; das Blog übernimmt keine Verantwortung für deren dauerhafte Verfügbarkeit.
- Upload für Artikel (im Redaktions-Backend) und für Kommentare (im Frontend, für angemeldete Nutzer).
- Erlaubte Formate: JPEG, PNG, WebP, GIF. Serverseitige Validierung anhand des tatsächlichen Datei-Inhalts (nicht nur Dateiendung/MIME-Header des Clients).
- Maximale Dateigröße: konfigurierbar über `Media:ArticleMaxBytes` (Standard
  10 MB) und `Media:CommentMaxBytes` (Standard 4 MB).
- Nach Upload: serverseitige Verarbeitung
  - Resize auf maximale Kantenlänge (`Media:MaxEdgePixels`, Standard 1600)
  - Konvertierung nach WebP (`Media:ConvertToWebP`, Standard `true`)
  - Entfernen von EXIF-Metadaten (Datenschutz — verhindert versehentliche Preisgabe von Standortdaten etc.)
- Speicherung: standardmäßig lokal unter `wwwroot/uploads`
  (`LocalDiskStorageService`, `Media:Provider = Local`). Für Produktion ist
  S3-kompatibler Storage (`S3StorageService`) konfigurierbar.
  `MediaAsset.StoragePath` referenziert den Storage-Key.
- Eine CDN-Schicht oder signierte URLs sind derzeit **nicht** implementiert.

### Moderation von Kommentar-Bildern
- Bild-Anhänge an Kommentaren folgen demselben Moderationsstatus wie der zugehörige `Comment` (kein separater Freigabeprozess nötig, aber technisch trennbar für spätere Erweiterung, z. B. automatisierte Bilderkennung).

## Teil B — Video-Verknüpfung (oEmbed)

### Funktionale Anforderungen
- Nutzer/Redakteur fügt eine oder mehrere Video-URLs ein (YouTube, Vimeo, X/Twitter, TikTok, ggf. weitere) — eine URL pro Zeile.
- **Eigene/extern gehostete Videos (BR-054):** Die Einbindung ist grundsätzlich vorgesehen,
  ohne dass das Blog das Video selbst speichern oder ausliefern muss; die konkrete Plattform
  bleibt offen (kein Anbieter-Lock-in, BR-055). Eigenes Video-Hosting ist v1 weiterhin
  Out-of-Scope (siehe `00-Uebersicht.md`).
- Backend erkennt die Plattform anhand der URL-Struktur (Pattern-Matching) und setzt `VideoEmbed.Platform` entsprechend; unbekannte Muster werden als `Other` markiert und nicht automatisch eingebettet, sondern nur als Link dargestellt.
- Backend ruft den passenden **oEmbed-Endpunkt** der Plattform auf und speichert den zurückgegebenen `EmbedHtml` sowie `ThumbnailUrl` in `VideoEmbed`.
- Mehrere Videos pro Artikel werden als mehrere `VideoEmbed`-Zeilen gespeichert (1:n). Beim Speichern werden unveränderte URLs beibehalten, entfernte gelöscht und neue ergänzt.
- Auf der Artikelseite wird **pro Video ein Thumbnail** angezeigt; ein Klick öffnet das Video in einem neuen Tab. Es wird kein großer iframe-Player mehr unter dem Text gerendert.
- Der Abruf erfolgt serverseitig und wird zwischengespeichert (nicht bei jedem Seitenaufruf erneut) — bei Bedarf lässt sich der Cache erneuern (z. B. wenn eine Plattform ihr Embed-Format ändert).

### Sicherheit
- Beim Rendern wird **kein** vom Nutzer beeinflussbares HTML injiziert. Stattdessen wird die
  Video-ID serverseitig mit einem strikten Muster (YouTube: 11 Zeichen `[A-Za-z0-9_-]`,
  Vimeo: numerisch) aus der Original-URL extrahiert. Daraus werden eine feste Watch-URL
  (`youtube.com/watch?v={id}` bzw. `vimeo.com/{id}`) und – falls kein oEmbed-Thumbnail vorliegt –
  eine feste Thumbnail-URL (`i.ytimg.com/vi/{id}/hqdefault.jpg`) gebaut.
- Das gerenderte Thumbnail ist ein `<a target="_blank" rel="noopener noreferrer nofollow">`
  mit einem `<img>`. Es wird kein iframe und kein Fremd-HTML mehr ausgeliefert; das XSS-Risiko
  über manipulierte Embed-Inhalte entfällt.
- Plattformen, für die kein sicheres Thumbnail ermittelbar ist (X/TikTok liefern
  `blockquote`+`script`), werden als einfacher Link dargestellt.
- Der oEmbed-Abruf dient der Plattform-Erkennung und Thumbnail-Ermittlung; das
  zurückgegebene `EmbedHtml` wird gespeichert, aber nicht mehr roh ausgeliefert.
- **Datenschutz:** Thumbnails werden direkt vom Plattform-CDN geladen; dabei wird die
  Besucher-IP an den Anbieter übertragen. Das Video selbst wird erst nach dem Klick geladen.

## Akzeptanzkriterien

- [ ] Upload einer Datei mit falscher Endung, aber echtem Bildinhalt, wird korrekt anhand des Dateiinhalts validiert.
- [ ] EXIF-Daten sind nach Verarbeitung aus dem gespeicherten Bild entfernt.
- [ ] Eine eingefügte Video-URL einer nicht unterstützten Plattform wird als einfacher Link angezeigt, nicht als eingebettetes iframe.
- [ ] Mehrere Video-URLs erzeugen mehrere `VideoEmbed`-Zeilen und mehrere Thumbnails.
- [ ] Jedes Thumbnail öffnet das Video über einen Link mit `target="_blank"`; es wird kein iframe gerendert.
- [ ] Kommentar-Bild-Uploads sind auf ein kleineres Limit begrenzt als Artikel-Uploads.
- [ ] Ein Beitrag ohne Titelbild (externe URL oder Upload) kann nicht veröffentlicht werden.
- [ ] Ein externes Titelbild (URL) wird ohne eigenen Upload korrekt angezeigt.
