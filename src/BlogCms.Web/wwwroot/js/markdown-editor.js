// Mentalversagen — Markdown-Editor (EasyMDE) für die Artikelverwaltung
//
// Progressive Enhancement: Ohne JavaScript (oder ohne EasyMDE) bleibt das
// normale Textfeld samt Datei-Upload vollständig nutzbar. Der Editor wird nur
// initialisiert, wenn das Feld #ContentMarkdown vorhanden ist.
//
// Funktionen:
// - Getrennte Ansichten: „Quellcode" (CodeMirror mit Syntaxfarben) und
//   „Vorschau" (formatierter Endtext, serverseitig gerendert) — umschaltbar
//   über Toolbar-Buttons; in der Vorschau sind die Steuerzeichen verborgen.
// - MD-Upload: lokale .md/.markdown/.txt-Datei vom Rechner des Autors laden
//   und den Inhalt in den Editor übernehmen.
// - Download: den aktuellen Markdown-Quelltext als .md-Datei herunterladen.
// - Bild-Button: AJAX-Upload (/api/media/upload), fügt ![alt](url) ein und
//   merkt sich die Asset-Id im Hidden-Feld #UploadedImageIds.
// - Video-Button: hängt die URL an das VideoUrls-Feld an und fügt einen
//   Markdown-Verweis ein.
// - Bildergalerie (nur Create): hochgeladene Bilder als Thumbnails; Klick fügt
//   das Bild an der Cursorposition ein.
(function () {
    'use strict';

    var textarea = document.getElementById('ContentMarkdown');
    if (!textarea || typeof window.EasyMDE === 'undefined') {
        return;
    }

    var form = textarea.closest('form');
    var hiddenIds = document.getElementById('UploadedImageIds');
    var hiddenJson = document.getElementById('UploadedImagesJson');
    var tokenInput = form ? form.querySelector('input[name="__RequestVerificationToken"]') : null;
    var token = tokenInput ? tokenInput.value : '';

    // --- Galerie-Elemente (nur auf der Create-Seite vorhanden) --------------
    var galleryRoot = document.querySelector('[data-editor-images]');
    var galleryGrid = document.querySelector('[data-editor-images-grid]');
    var galleryEmpty = document.querySelector('[data-editor-images-empty]');
    var galleryUpload = document.querySelector('[data-editor-images-upload]');

    var uploadedImages = [];
    if (hiddenJson && hiddenJson.value) {
        try {
            var parsed = JSON.parse(hiddenJson.value);
            if (Array.isArray(parsed)) {
                uploadedImages = parsed;
            }
        } catch (err) {
            uploadedImages = [];
        }
    }

    function altFromFile(file) {
        return (file && file.name ? file.name : '').replace(/\.[^.]+$/, '');
    }

    function addUploadedId(id) {
        if (!hiddenIds || !id) {
            return;
        }
        var ids = hiddenIds.value ? hiddenIds.value.split(',') : [];
        if (ids.indexOf(id) === -1) {
            ids.push(id);
        }
        hiddenIds.value = ids.join(',');
    }

    function persistGallery() {
        if (hiddenJson) {
            hiddenJson.value = JSON.stringify(uploadedImages);
        }
    }

    function renderGallery() {
        if (!galleryGrid) {
            return;
        }

        galleryGrid.textContent = '';
        uploadedImages.forEach(function (image) {
            var button = document.createElement('button');
            button.type = 'button';
            button.className = 'mv-create__images-item';
            button.title = 'An der Cursorposition einfügen';

            var img = document.createElement('img');
            img.src = image.url;
            img.alt = image.alt || '';
            img.loading = 'lazy';
            img.decoding = 'async';
            button.appendChild(img);

            button.addEventListener('click', function () {
                insertImageMarkdown(image);
            });

            galleryGrid.appendChild(button);
        });

        var hasImages = uploadedImages.length > 0;
        galleryGrid.hidden = !hasImages;
        if (galleryEmpty) {
            galleryEmpty.hidden = hasImages;
        }
    }

    function addImage(id, url, alt) {
        if (!id || !url) {
            return;
        }
        if (!uploadedImages.some(function (image) { return image.id === id; })) {
            uploadedImages.push({ id: id, url: url, alt: alt || '' });
        }
        addUploadedId(id);
        persistGallery();
        renderGallery();
    }

    function insertImageMarkdown(image) {
        var alt = image.alt || '';
        editor.codemirror.replaceSelection('![' + alt + '](' + image.url + ')');
        editor.codemirror.focus();
    }

    // --- Upload -------------------------------------------------------------
    function uploadFile(file) {
        var data = new FormData();
        data.append('file', file);

        return fetch('/api/media/upload', {
            method: 'POST',
            body: data,
            headers: token ? { 'RequestVerificationToken': token } : {}
        }).then(function (response) {
            return response.json().then(function (body) {
                if (!response.ok) {
                    throw new Error(body && body.error ? body.error : 'Upload fehlgeschlagen.');
                }
                return body;
            });
        });
    }

    function uploadImage(file, onSuccess, onError) {
        uploadFile(file)
            .then(function (result) {
                addImage(result.id, result.url, altFromFile(file));
                onSuccess(result.url);
            })
            .catch(function (error) {
                onError(error && error.message ? error.message : 'Upload fehlgeschlagen.');
            });
    }

    function pickAndUpload() {
        var input = document.createElement('input');
        input.type = 'file';
        input.accept = 'image/*';
        input.multiple = true;
        input.addEventListener('change', function () {
            Array.prototype.slice.call(input.files || []).forEach(function (file) {
                uploadFile(file)
                    .then(function (result) {
                        addImage(result.id, result.url, altFromFile(file));
                    })
                    .catch(function (error) {
                        window.alert(error && error.message ? error.message : 'Upload fehlgeschlagen.');
                    });
            });
        });
        input.click();
    }

    // --- MD-Datei-Upload (lokale .md-Datei in den Editor laden) --------------
    function importMarkdownFile(editor) {
        var input = document.createElement('input');
        input.type = 'file';
        input.accept = '.md,.markdown,.txt,text/markdown,text/plain';
        input.addEventListener('change', function () {
            var file = (input.files || [])[0];
            if (!file) {
                return;
            }

            var reader = new FileReader();
            reader.onload = function () {
                var content = String(reader.result || '');
                if (!content) {
                    window.alert('Die Datei ist leer.');
                    return;
                }

                // Vorhandenen Inhalt ersetzen und die Textarea synchron halten.
                editor.value(content);
                textarea.value = content;
                editor.codemirror.focus();
            };
            reader.onerror = function () {
                window.alert('Die Datei konnte nicht gelesen werden.');
            };
            reader.readAsText(file, 'utf-8');
        });
        input.click();
    }

    // --- Download des Markdown-Quelltexts ------------------------------------
    function downloadMarkdown(editor) {
        var content = editor.value() || '';
        var blob = new Blob([content], { type: 'text/markdown;charset=utf-8' });
        var url = URL.createObjectURL(blob);

        var link = document.createElement('a');
        link.href = url;
        link.download = buildFileName();
        document.body.appendChild(link);
        link.click();
        document.body.removeChild(link);
        URL.revokeObjectURL(url);
    }

    function buildFileName() {
        var titleField = document.getElementById('Title');
        var base = titleField && titleField.value ? titleField.value : 'akte';
        var slug = base.toLowerCase()
            .replace(/ä/g, 'ae').replace(/ö/g, 'oe').replace(/ü/g, 'ue')
            .replace(/ß/g, 'ss')
            .replace(/[^a-z0-9]+/g, '-')
            .replace(/^-+|-+$/g, '');
        return (slug || 'akte') + '.md';
    }

    function insertVideo(editor) {
        var url = window.prompt('Video-URL (YouTube, Vimeo, X, TikTok):');
        if (!url) {
            return;
        }

        url = url.trim();

        // Bereits erfasste URLs werden nicht dupliziert; jede URL steht in einer
        // eigenen Zeile.
        var field = document.getElementById('VideoUrls');
        if (field) {
            var lines = field.value
                .split('\n')
                .map(function (line) { return line.trim(); })
                .filter(function (line) { return line.length > 0; });

            var exists = lines.some(function (line) {
                return line.toLowerCase() === url.toLowerCase();
            });

            if (!exists) {
                lines.push(url);
                field.value = lines.join('\n');
                field.dispatchEvent(new Event('change', { bubbles: true }));
            }
        }

        // Sichtbarer Verweis im Textlauf; das Video erscheint zusätzlich als
        // Thumbnail unter dem Artikel (bestehende VideoEmbed-Logik).
        editor.codemirror.replaceSelection('[▶ Video ansehen](' + url + ')');
    }

    // --- Clientseitige Markdown-Vorschau (kein Server-Roundtrip) -----------
    // Relative Bildpfade (z. B. "uploads/bild.webp") werden auf die Wurzel
    // bezogen, damit sie in der Vorschau genauso laden wie im späteren Artikel.
    function absolutizeImages(html) {
        var container = document.createElement('div');
        container.innerHTML = html;
        container.querySelectorAll('img[src]').forEach(function (img) {
            var src = img.getAttribute('src') || '';
            if (src && !/^(https?:)?\/\//i.test(src) && src.charAt(0) !== '/') {
                img.src = '/' + src.replace(/^\.?\//, '');
            }
        });
        return container.innerHTML;
    }

    function renderMarkdown(text) {
        var html;
        if (window.marked && typeof window.marked.parse === 'function') {
            html = window.marked.parse(text || '');
        } else {
            // Fallback: Text sicher als Absatz ausgeben.
            var div = document.createElement('div');
            div.textContent = text || '';
            html = '<p>' + div.innerHTML.replace(/\n/g, '<br>') + '</p>';
        }
        return absolutizeImages(html);
    }

    // --- Live-Vorschau der gesamten Beitragseingabe ------------------------
    var previewRoot = document.querySelector('[data-live-preview]');
    var previewTitle = previewRoot ? previewRoot.querySelector('[data-preview-title]') : null;
    var previewExcerpt = previewRoot ? previewRoot.querySelector('[data-preview-excerpt]') : null;
    var previewContent = previewRoot ? previewRoot.querySelector('[data-preview-content]') : null;
    var previewCategory = previewRoot ? previewRoot.querySelector('[data-preview-category]') : null;
    var previewOrigin = previewRoot ? previewRoot.querySelector('[data-preview-origin]') : null;
    var previewImage = previewRoot ? previewRoot.querySelector('[data-preview-image]') : null;
    var previewImageSrc = previewRoot ? previewRoot.querySelector('[data-preview-image-src]') : null;

    function fieldValue(id) {
        var field = document.getElementById(id);
        return field ? field.value : '';
    }

    function selectedText(id) {
        var field = document.getElementById(id);
        if (!field || field.selectedIndex < 0) {
            return '';
        }
        return field.options[field.selectedIndex].text;
    }

    function updateLivePreview() {
        if (!previewRoot) {
            return;
        }

        var title = fieldValue('Title').trim();
        var excerpt = fieldValue('Excerpt').trim();
        var markdown = editor.value() || '';
        var category = selectedText('CategoryId');
        var origin = selectedText('Origin');
        var imageUrl = fieldValue('TitleImageUrl').trim();

        if (previewTitle) {
            previewTitle.textContent = title || 'Dein Titel erscheint hier';
        }
        if (previewExcerpt) {
            previewExcerpt.textContent = excerpt || 'Die Kurzbeschreibung erscheint hier.';
        }
        if (previewCategory) {
            previewCategory.textContent = (category || 'UNDEFINED').toUpperCase();
        }
        if (previewOrigin) {
            previewOrigin.textContent = origin || 'Mensch';
        }
        if (previewContent) {
            previewContent.innerHTML = markdown.trim()
                ? renderMarkdown(markdown)
                : '<p class="text-muted">Der gerenderte Beitragstext erscheint hier, sobald du zu schreiben beginnst.</p>';
        }
        if (previewImage && previewImageSrc) {
            if (imageUrl) {
                previewImageSrc.src = imageUrl;
                previewImage.hidden = false;
            } else {
                previewImage.hidden = true;
                previewImageSrc.removeAttribute('src');
            }
        }
    }

    var livePreviewTimer = null;
    function scheduleLivePreview() {
        if (livePreviewTimer) {
            window.clearTimeout(livePreviewTimer);
        }
        livePreviewTimer = window.setTimeout(updateLivePreview, 150);
    }

    ['Title', 'Excerpt', 'TitleImageUrl', 'CategoryId', 'Origin'].forEach(function (id) {
        var field = document.getElementById(id);
        if (field) {
            field.addEventListener('input', scheduleLivePreview);
            field.addEventListener('change', scheduleLivePreview);
        }
    });

    var scrollPreview = document.querySelector('[data-scroll-preview]');
    var previewDetails = document.querySelector('[data-preview-details]');
    if (scrollPreview && previewRoot) {
        scrollPreview.addEventListener('click', function () {
            if (previewDetails) {
                previewDetails.open = true;
            }
            previewRoot.scrollIntoView({ behavior: 'smooth', block: 'start' });
        });
    }

    var editor = new window.EasyMDE({
        element: textarea,
        autoDownloadFontAwesome: false,
        spellChecker: false,
        status: false,
        minHeight: '320px',
        placeholder: 'Akte verfassen …',
        toolbar: [
            'bold', 'italic', 'heading', '|',
            'quote', 'unordered-list', 'ordered-list', '|',
            'link', 'image',
            {
                name: 'video',
                action: insertVideo,
                className: 'fa fa-video-camera',
                title: 'Video einfügen'
            },
            {
                name: 'import-md',
                action: importMarkdownFile,
                className: 'fa fa-folder-open',
                title: 'Markdown-Datei vom Rechner laden'
            },
            {
                name: 'download-md',
                action: downloadMarkdown,
                className: 'fa fa-download',
                title: 'Markdown-Quelltext herunterladen'
            },
            '|',
            'preview', 'side-by-side', 'fullscreen', '|',
            'guide'
        ],
        imageUploadFunction: uploadImage,
        previewRender: function (plainText) {
            return renderMarkdown(plainText);
        }
    });

    // Synchronisiere den Inhalt bei Änderungen und verbindlich beim Absenden des Formulars.
    editor.codemirror.on('change', function () {
        textarea.value = editor.value();
        scheduleLivePreview();
    });

    if (form) {
        form.addEventListener('submit', function () {
            textarea.value = editor.value();
        });
    }

    // Galerie initialisieren und Upload-Button verdrahten.
    if (galleryRoot) {
        renderGallery();
        if (galleryUpload) {
            galleryUpload.addEventListener('click', pickAndUpload);
        }
    }

    // Erste Vorschau direkt beim Laden erzeugen.
    updateLivePreview();
})();
