// Mentalversagen — Progressive Enhancement
//
// 1. Scroll-Reveal für Archiv-Elemente (.mv-case, .mv-doc, .mv-teaser,
//    .mv-filter, .mv-comment). Ohne JavaScript bleibt der Inhalt vollständig
//    sichtbar: Die Verbergungs-Klassen (.mv-reveal/.mv-lift) werden erst hier
//    gesetzt. Bei prefers-reduced-motion oder fehlendem IntersectionObserver
//    wird das Enhancement komplett übersprungen.
// 2. Lightbox für Bild-Thumbnails (Artikel-Galerie und Kommentarbilder).
// 3. „Markdown kopieren"-Buttons der Admin-Bilderverwaltung.
// 4. Hashtag-Autocomplete und REST-Grid der Startseite.
// 5. Sicherheitsabfrage der Registrierung (Bedienkomfort, Prüfung im Server).
// 6. Vorprüfung der Dateigröße bei Bild-Uploads (verbindlich prüft der Server).

(function () {
    'use strict';

    if (!('IntersectionObserver' in window)) {
        return;
    }

    var reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
    if (reduceMotion.matches) {
        return;
    }

    var targets = document.querySelectorAll(
        '.mv-case, .mv-doc, .mv-teaser, .mv-filter, .mv-comment'
    );
    if (targets.length === 0) {
        return;
    }

    var observer = new IntersectionObserver(function (entries) {
        entries.forEach(function (entry) {
            if (!entry.isIntersecting) {
                return;
            }
            entry.target.classList.add('is-visible');
            observer.unobserve(entry.target);
        });
    }, { rootMargin: '0px 0px -8% 0px', threshold: 0.05 });

    targets.forEach(function (el) {
        el.classList.add('mv-reveal');
        if (!el.classList.contains('mv-case')) {
            el.classList.add('mv-lift');
        }
        observer.observe(el);
    });
})();

// Mentalversagen — Sicherheitsabfrage der Registrierung
//
// WICHTIG: Die eigentliche Prüfung findet immer auf dem Server statt (signierter
// Token + Mindestzeit). Dieses Modul verbessert nur die Bedienung: Der Absenden-
// Button wird erst nach einer Eingabe freigegeben, es gibt Live-Feedback und
// einen Knopf für eine neue Aufgabe. Ohne JavaScript bleibt das Formular
// vollständig nutzbar.
(function () {
    'use strict';

    var root = document.querySelector('[data-captcha]');
    if (!root) {
        return;
    }

    var input = root.querySelector('input[name="CaptchaAnswer"]');
    var tokenField = root.querySelector('input[name="CaptchaToken"]');
    var question = root.querySelector('[data-captcha-question]');
    var hint = root.querySelector('[data-captcha-hint]');
    var refresh = root.querySelector('[data-captcha-refresh]');
    var submit = document.querySelector('[data-captcha-submit]');
    var endpoint = root.getAttribute('data-captcha-endpoint');

    var defaultHint = hint ? hint.textContent : '';

    function updateSubmitState() {
        if (!submit || !input) {
            return;
        }
        submit.disabled = input.value.trim().length === 0;
    }

    if (input) {
        input.addEventListener('input', function () {
            updateSubmitState();
            if (hint) {
                hint.textContent = input.value.trim().length > 0
                    ? 'Antwort eingetragen — geprüft wird sie beim Absenden.'
                    : defaultHint;
            }
        });
        updateSubmitState();
    }

    if (refresh && endpoint) {
        refresh.addEventListener('click', function () {
            refresh.disabled = true;

            fetch(endpoint, { headers: { 'Accept': 'application/json' } })
                .then(function (response) { return response.ok ? response.json() : null; })
                .then(function (data) {
                    if (!data) {
                        return;
                    }
                    if (question) {
                        question.textContent = data.question;
                    }
                    if (tokenField) {
                        tokenField.value = data.token;
                    }
                    if (input) {
                        input.value = '';
                        input.focus();
                    }
                    if (hint) {
                        hint.textContent = defaultHint;
                    }
                    updateSubmitState();
                })
                .catch(function () {
                    // Fehler ignorieren: Der Server prüft die Aufgabe ohnehin.
                })
                .then(function () { refresh.disabled = false; });
        });
    }
})();

// Mentalversagen — Hashtag-Autocomplete und REST-Grid (Startseite)
//
// Nach dem Laden holt die Seite die Hashtag-Liste per REST (/api/hashtags).
// Beim Tippen erscheint ein Dropdown mit passenden Hashtags (Maus, Pfeiltasten,
// Enter, Escape). Eine Auswahl oder eine geänderte Sortierung aktualisiert das
// Grid per REST (/api/articles) ohne Neuladen. Ohne JavaScript bleibt das
// serverseitig gerenderte Grid sichtbar und die Suchbox ist ein normales Feld.
(function () {
    'use strict';

    var tools = document.querySelector('[data-article-tools]');
    if (!tools) {
        return;
    }

    var grid = document.querySelector('[data-article-grid]');
    var emptyMessage = document.querySelector('[data-grid-empty]');
    var heading = document.querySelector('[data-grid-heading]');
    var status = document.querySelector('[data-filter-status]');
    var searchRoot = tools.querySelector('[data-autocomplete]');
    var input = searchRoot ? searchRoot.querySelector('.mv-search__input') : null;
    var list = searchRoot ? searchRoot.querySelector('.mv-search__list') : null;
    var categorySelect = tools.querySelector('.mv-category__select');
    var sortSelect = tools.querySelector('.mv-sort__select');

    var apiUrl = tools.getAttribute('data-api') || '/api/articles';
    var hashtagApiUrl = tools.getAttribute('data-hashtag-api') || '/api/hashtags';
    var basePageSize = parseInt(tools.getAttribute('data-page-size'), 10) || 6;
    var filteredPageSize = parseInt(tools.getAttribute('data-filtered-page-size'), 10) || 12;

    var hashtags = [];
    var activeHashtag = null;
    var activeCategories = [];
    var activeHashtags = [];
    var filterMatch = 'any';
    var activeIndex = -1;
    var requestCounter = 0;

    // --- Filterzustand aus der URL lesen (bookmark-fähig) -----------------
    (function readInitialFilters() {
        var params = new URLSearchParams(window.location.search);
        var categoryParam = params.get('categories') || params.get('category') || '';
        var hashtagParam = params.get('hashtags') || params.get('hashtag') || '';
        activeCategories = categoryParam.split(',').map(function (s) { return s.trim(); }).filter(Boolean);
        activeHashtags = hashtagParam.split(',').map(function (s) { return s.trim(); }).filter(Boolean);
        filterMatch = (params.get('match') || 'any').toLowerCase() === 'all' ? 'all' : 'any';

        if (categorySelect && activeCategories.length === 1) {
            categorySelect.value = activeCategories[0];
        }
        if (activeHashtags.length > 0) {
            activeHashtag = { name: activeHashtags[0], slug: activeHashtags[0] };
            if (input) {
                input.value = '#' + activeHashtags[0];
            }
        }
    })();

    function toArray(nodeList) {
        return Array.prototype.slice.call(nodeList);
    }

    function el(tag, className, text) {
        var node = document.createElement(tag);
        if (className) {
            node.className = className;
        }
        if (text !== undefined && text !== null) {
            node.textContent = text;
        }
        return node;
    }

    function articleUrl(slug) {
        return '/Articles/Details?slug=' + encodeURIComponent(slug || '');
    }

    // --- Hashtag-Liste per REST laden -------------------------------------
    fetch(hashtagApiUrl, { headers: { 'Accept': 'application/json' } })
        .then(function (response) { return response.ok ? response.json() : []; })
        .then(function (data) { hashtags = Array.isArray(data) ? data : []; })
        .catch(function () { hashtags = []; });

    // --- Grid per REST aktualisieren --------------------------------------
    function loadArticles() {
        var params = new URLSearchParams();
        var selectedCategory = categorySelect && categorySelect.value ? categorySelect.value : null;
        var categories = activeCategories.slice();
        if (selectedCategory && categories.indexOf(selectedCategory) === -1) {
            categories = [selectedCategory];
        }
        if (categories.length > 0) {
            params.set('categories', categories.join(','));
        }
        if (activeHashtags.length > 0) {
            params.set('hashtags', activeHashtags.join(','));
        }
        if (filterMatch === 'all') {
            params.set('match', 'all');
        }
        if (sortSelect && sortSelect.value) {
            params.set('sort', sortSelect.value);
        }
        params.set('pageSize', String(
            categories.length > 0 || activeHashtags.length > 0 ? filteredPageSize : basePageSize));

        syncUrl(categories, activeHashtags);

        var requestId = ++requestCounter;
        if (grid) {
            grid.setAttribute('aria-busy', 'true');
        }

        fetch(apiUrl + '?' + params.toString(), { headers: { 'Accept': 'application/json' } })
            .then(function (response) { return response.ok ? response.json() : null; })
            .then(function (data) {
                if (requestId !== requestCounter || !data) {
                    return;
                }
                renderGrid(data.items || []);
                updateStatus(data.total || 0);
                if (grid) {
                    grid.removeAttribute('aria-busy');
                }
            })
            .catch(function () {
                // Fehler: das bisherige Grid bleibt unverändert stehen.
                if (grid) {
                    grid.removeAttribute('aria-busy');
                }
            });
    }

    function syncUrl(categories, hashtags) {
        var params = new URLSearchParams();
        if (categories.length > 0) {
            params.set('categories', categories.join(','));
        }
        if (hashtags.length > 0) {
            params.set('hashtags', hashtags.join(','));
        }
        if (filterMatch === 'all') {
            params.set('match', 'all');
        }
        if (sortSelect && sortSelect.value && sortSelect.value !== 'Newest') {
            params.set('sort', sortSelect.value);
        }
        var query = params.toString();
        window.history.replaceState(null, '', window.location.pathname + (query ? '?' + query : ''));
    }

    function renderGrid(items) {
        if (!grid) {
            return;
        }

        grid.textContent = '';
        items.forEach(function (article) {
            grid.appendChild(renderCard(article));
        });

        if (emptyMessage) {
            emptyMessage.hidden = items.length > 0;
        }
        if (heading) {
            var selectedCategory = categorySelect && categorySelect.value ? categorySelect.value : null;
            if (activeHashtags.length > 0) {
                heading.textContent = 'Akten zu ' +
                    activeHashtags.map(function (h) { return '#' + h; }).join(', ');
            } else if (activeCategories.length > 0) {
                heading.textContent = 'Akten in ' + activeCategories.join(', ');
            } else if (selectedCategory) {
                heading.textContent = 'Akten in ' +
                    categorySelect.options[categorySelect.selectedIndex].text;
            } else {
                heading.textContent = 'Neueste Akten';
            }
        }
    }

    function originBadge(article) {
        var origin = String(article.origin || 'Human').toLowerCase();
        var description = article.originDescription || 'Von einem Menschen erstellt';
        var badge = el('span', 'mv-origin-badge mv-origin-badge--' + origin);
        badge.title = description;
        badge.setAttribute('aria-label', description);
        badge.setAttribute('role', 'img');

        var svg;
        if (origin === 'ai') {
            svg = '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><rect x="4" y="7" width="16" height="12" rx="3"></rect><circle cx="9" cy="13" r="1.4"></circle><circle cx="15" cy="13" r="1.4"></circle><path d="M12 3v4M8 19v2M16 19v2"></path></svg>';
        } else if (origin === 'hybrid') {
            svg = '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><circle cx="9" cy="8" r="3"></circle><path d="M3 20c0-3 3-5 6-5s6 2 6 5"></path><path d="M18 4l1 2 2 1-2 1-1 2-1-2-2-1 2-1z"></path></svg>';
        } else {
            svg = '<svg viewBox="0 0 24 24" width="16" height="16" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><circle cx="12" cy="8" r="4"></circle><path d="M4 21c0-4 4-6 8-6s8 2 8 6"></path></svg>';
        }

        badge.innerHTML = svg;
        return badge;
    }

    function renderCard(article) {
        var card = el('article', 'mv-case');
        if (article.categoryColor) {
            card.style.setProperty('--category-color', article.categoryColor);
        }

        var head = el('div', 'mv-case__head');
        var headLeft = el('span', 'mv-case__head-left');
        headLeft.appendChild(originBadge(article));
        headLeft.appendChild(el('span', null,
            'ARCHIV ' + String(article.categoryLabel || article.category || 'undefined').toUpperCase()));
        head.appendChild(headLeft);
        head.appendChild(el('span', 'text-end', '#' + (article.archiveCode || '')));
        card.appendChild(head);

        if (article.imageUrl) {
            var imageLink = el('a', 'mv-case__img');
            imageLink.href = articleUrl(article.slug);
            var image = el('img');
            image.src = article.imageUrl;
            image.alt = article.title || '';
            image.loading = 'lazy';
            image.decoding = 'async';
            imageLink.appendChild(image);
            card.appendChild(imageLink);
        }

        var body = el('div', 'mv-case__body');
        var title = el('h3', 'mv-case__title');
        var titleLink = el('a', null, article.title || '');
        titleLink.href = articleUrl(article.slug);
        title.appendChild(titleLink);
        body.appendChild(title);

        if (article.excerpt) {
            body.appendChild(el('p', 'mv-case__excerpt', article.excerpt));
        }

        var meta = el('div', 'mv-case__meta');
        meta.appendChild(el('span', 'mv-badge mv-badge--open', '? OFFEN'));
        meta.appendChild(el('span', null, article.accessLabel || ''));
        meta.appendChild(el('span', null, article.publishedAt || ''));
        body.appendChild(meta);

        // Kennzahlen wie im serverseitigen Partial _ArticleCard: Bewertungen als
        // Zeile, die Aufrufe stehen mit stimmungsfarbigem Auge im Footer.
        var stats = el('div', 'mv-case__stats');
        stats.title = 'Positive und negative Bewertungen';
        var stat = function (symbol, value, title) {
            var span = el('span', null, symbol + ' ' + (value || 0));
            span.title = title;
            return span;
        };
        stats.appendChild(stat('\u25B2', article.likes, 'Positive Bewertungen'));
        stats.appendChild(stat('\u25BC', article.thumbsDown, 'Negative Bewertungen'));
        body.appendChild(stats);

        card.appendChild(body);

        var likes = article.likes || 0;
        var dislikes = article.thumbsDown || 0;
        var viewsClass = likes > dislikes
            ? 'mv-case__views--up'
            : dislikes > likes ? 'mv-case__views--down' : '';
        var viewsTitle = likes > dislikes
            ? '\u00dcberwiegend positiv bewertet \u2014 Aufrufe dieses Beitrags'
            : dislikes > likes
                ? '\u00dcberwiegend negativ bewertet \u2014 Aufrufe dieses Beitrags'
                : 'Aufrufe dieses Beitrags';

        var footer = el('div', 'mv-case__footer');
        footer.appendChild(el('span', null, article.author || 'Archiv'));

        // Ersetzt den "WEITER"-Link: die ganze Karte ist klickbar (Handler unten).
        var views = el('span', 'mv-case__views' + (viewsClass ? ' ' + viewsClass : ''), '');
        views.title = viewsTitle;
        views.setAttribute('aria-label', viewsTitle);
        views.innerHTML = '<svg class="mv-case__eye" viewBox="0 0 24 24" width="15" height="15" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"><path d="M1 12s4-7 11-7 11 7 11 7-4 7-11 7-11-7-11-7z"></path><circle cx="12" cy="12" r="3"></circle></svg> ' + (article.views || 0);
        footer.appendChild(views);

        card.appendChild(footer);

        return card;
    }

    function updateStatus(total) {
        if (!status) {
            return;
        }

        var selectedCategory = categorySelect && categorySelect.value ? categorySelect.value : null;
        status.textContent = '';
        if (activeHashtags.length === 0 && activeCategories.length === 0 && !selectedCategory) {
            status.hidden = true;
            return;
        }

        var labels = [];
        if (activeHashtags.length > 0) {
            labels.push(activeHashtags.map(function (h) { return '#' + h; }).join(', '));
        }
        if (activeCategories.length > 0) {
            labels.push(activeCategories.join(', '));
        } else if (selectedCategory) {
            labels.push(categorySelect.options[categorySelect.selectedIndex].text);
        }

        status.hidden = false;
        status.appendChild(document.createTextNode(
            'Gefiltert nach ' + labels.join(' \u00b7 ') + ' \u00b7 ' + total + ' Treffer'));

        var reset = el('a', 'mv-filter-status__reset', 'Zur\u00fccksetzen');
        reset.href = '#';
        reset.addEventListener('click', function (event) {
            event.preventDefault();
            clearFilter();
        });
        status.appendChild(reset);
    }

    // --- Autocomplete ------------------------------------------------------
    function openList() {
        if (!list || !input) {
            return;
        }
        list.hidden = false;
        input.setAttribute('aria-expanded', 'true');
    }

    function closeList() {
        if (!list || !input) {
            return;
        }
        list.hidden = true;
        input.setAttribute('aria-expanded', 'false');
        activeIndex = -1;
    }

    function renderOptions(term) {
        if (!list) {
            return;
        }

        var query = String(term || '').replace(/^#/, '').trim().toLowerCase();
        var matches = hashtags.filter(function (hashtag) {
            return !query || hashtag.name.toLowerCase().indexOf(query) !== -1;
        }).slice(0, 8);

        list.textContent = '';
        activeIndex = -1;

        if (matches.length === 0) {
            list.appendChild(el('li', 'mv-search__empty', 'Keine passenden Hashtags'));
            openList();
            return;
        }

        matches.forEach(function (hashtag) {
            var option = el('li', 'mv-search__option');
            option.setAttribute('role', 'option');
            option.setAttribute('aria-selected', 'false');
            option.__hashtag = hashtag;
            option.appendChild(el('span', null, '#' + hashtag.name));
            option.appendChild(el('span', 'mv-search__option-count', String(hashtag.count)));
            option.addEventListener('mousedown', function (event) {
                // Fokus im Eingabefeld halten, damit blur das Dropdown nicht schließt.
                event.preventDefault();
                selectHashtag(hashtag);
            });
            list.appendChild(option);
        });

        openList();
    }

    function highlightOption() {
        if (!list) {
            return;
        }

        toArray(list.querySelectorAll('.mv-search__option')).forEach(function (option, index) {
            var selected = index === activeIndex;
            option.setAttribute('aria-selected', selected ? 'true' : 'false');
            if (selected && option.scrollIntoView) {
                option.scrollIntoView({ block: 'nearest' });
            }
        });
    }

    function selectHashtag(hashtag) {
        activeHashtag = { name: hashtag.name, slug: hashtag.slug };
        activeHashtags = [hashtag.slug];
        if (input) {
            input.value = '#' + hashtag.name;
        }
        closeList();
        loadArticles();
    }

    function clearFilter() {
        activeHashtag = null;
        activeHashtags = [];
        activeCategories = [];
        filterMatch = 'any';
        if (input) {
            input.value = '';
        }
        if (categorySelect) {
            categorySelect.value = '';
        }
        closeList();
        loadArticles();
    }

    if (input && list) {
        input.addEventListener('input', function () { renderOptions(input.value); });
        input.addEventListener('focus', function () { renderOptions(input.value); });
        input.addEventListener('blur', function () { window.setTimeout(closeList, 120); });
        input.addEventListener('keydown', function (event) {
            var options = toArray(list.querySelectorAll('.mv-search__option'));

            if (event.key === 'ArrowDown') {
                event.preventDefault();
                if (list.hidden) {
                    renderOptions(input.value);
                    return;
                }
                activeIndex = Math.min(activeIndex + 1, options.length - 1);
                highlightOption();
            } else if (event.key === 'ArrowUp') {
                event.preventDefault();
                activeIndex = Math.max(activeIndex - 1, 0);
                highlightOption();
            } else if (event.key === 'Enter') {
                if (activeIndex >= 0 && options[activeIndex] && options[activeIndex].__hashtag) {
                    event.preventDefault();
                    selectHashtag(options[activeIndex].__hashtag);
                }
            } else if (event.key === 'Escape') {
                closeList();
            }
        });
    }

    if (categorySelect) {
        categorySelect.addEventListener('change', function () {
            activeCategories = categorySelect.value ? [categorySelect.value] : [];
            loadArticles();
        });
    }

    if (sortSelect) {
        sortSelect.addEventListener('change', function () { loadArticles(); });
    }

    // --- Bookmark-Button: aktuelle Filter-URL in die Zwischenablage --------
    var bookmarkButton = document.querySelector('[data-bookmark-url]');
    var bookmarkHint = document.querySelector('[data-bookmark-hint]');
    if (bookmarkButton) {
        var bookmarkTitle = bookmarkButton.getAttribute('title')
            || 'Diese Auswahl als Lesezeichen speichern';
        var bookmarkResetTimer = null;

        var showBookmarkFeedback = function () {
            var copied = 'Link kopiert – jetzt als Lesezeichen speichern';
            bookmarkButton.setAttribute('title', copied);
            bookmarkButton.setAttribute('aria-label', copied);
            if (bookmarkHint) {
                bookmarkHint.textContent = 'Link kopiert.';
            }
            if (bookmarkResetTimer) {
                window.clearTimeout(bookmarkResetTimer);
            }
            bookmarkResetTimer = window.setTimeout(function () {
                bookmarkButton.setAttribute('title', bookmarkTitle);
                bookmarkButton.setAttribute('aria-label', bookmarkTitle);
                if (bookmarkHint) {
                    bookmarkHint.textContent = '';
                }
            }, 2500);
        };

        bookmarkButton.addEventListener('click', function () {
            var url = window.location.href;
            if (navigator.clipboard && navigator.clipboard.writeText) {
                navigator.clipboard.writeText(url).then(showBookmarkFeedback, function () {
                    window.prompt('URL kopieren:', url);
                });
            } else {
                window.prompt('URL kopieren:', url);
            }
        });
    }
})();

// Mentalversagen — Lightbox für Bild-Thumbnails (Progressive Enhancement)
//
// Gilt für alle Links mit data-lightbox: Artikel-Galerie (.mv-gallery__item)
// und Kommentar-Thumbnails (.mv-thumb). Ohne JavaScript öffnet der Link die
// Bilddatei direkt (href). Mit JavaScript wird ein barrierefreies Overlay
// geöffnet:
// - ESC und Klick auf den Hintergrund schließen
// - Der Fokus wird im Dialog gehalten und beim Schließen zurückgegeben
// - role="dialog" + aria-modal für Screenreader
(function () {
    'use strict';

    var links = Array.prototype.slice.call(document.querySelectorAll('a[data-lightbox]'));
    if (links.length === 0) {
        return;
    }

    function closeLightbox(overlay, previouslyFocused, onKey) {
        overlay.remove();
        document.removeEventListener('keydown', onKey);
        if (previouslyFocused && typeof previouslyFocused.focus === 'function') {
            previouslyFocused.focus();
        }
    }

    function openLightbox(link) {
        var thumb = link.querySelector('img');
        var alt = thumb ? (thumb.alt || '') : '';

        var overlay = document.createElement('div');
        overlay.className = 'mv-lightbox';
        overlay.setAttribute('role', 'dialog');
        overlay.setAttribute('aria-modal', 'true');
        overlay.setAttribute('aria-label', 'Bildansicht');

        var full = document.createElement('img');
        full.className = 'mv-lightbox__img';
        full.src = link.getAttribute('href');
        full.alt = alt;

        var close = document.createElement('button');
        close.type = 'button';
        close.className = 'btn btn-outline-secondary mv-lightbox__close';
        close.textContent = 'Schließen ✕';

        var previouslyFocused = document.activeElement;

        function onKey(e) {
            if (e.key === 'Escape') {
                e.preventDefault();
                closeLightbox(overlay, previouslyFocused, onKey);
            } else if (e.key === 'Tab') {
                // Einfacher Fokus-Fang: nur der Schließen-Button ist bedienbar.
                e.preventDefault();
                close.focus();
            }
        }

        overlay.addEventListener('click', function (e) {
            if (e.target === overlay) {
                closeLightbox(overlay, previouslyFocused, onKey);
            }
        });
        close.addEventListener('click', function () {
            closeLightbox(overlay, previouslyFocused, onKey);
        });

        overlay.appendChild(full);
        if (alt) {
            var caption = document.createElement('p');
            caption.className = 'mv-lightbox__caption';
            caption.textContent = alt;
            overlay.appendChild(caption);
        }
        overlay.appendChild(close);
        document.body.appendChild(overlay);
        close.focus();
        document.addEventListener('keydown', onKey);
    }

    links.forEach(function (link) {
        link.addEventListener('click', function (e) {
            e.preventDefault();
            openLightbox(link);
        });
    });
})();

// Mentalversagen — „Markdown kopieren"-Buttons der Admin-Bilderverwaltung
//
// Kopiert das Markdown-Snippet (input value) in die Zwischenablage.
// Fallback ohne Clipboard-API: Das Feld wird selektiert, sodass der
// Text manuell kopiert werden kann.
(function () {
    'use strict';

    var buttons = Array.prototype.slice.call(document.querySelectorAll('[data-copy]'));
    if (buttons.length === 0) {
        return;
    }

    buttons.forEach(function (btn) {
        btn.addEventListener('click', function () {
            var input = btn.parentElement && btn.parentElement.querySelector('input');
            if (!input) {
                return;
            }

            function done() {
                var original = btn.textContent;
                btn.textContent = 'Kopiert ✓';
                window.setTimeout(function () { btn.textContent = original; }, 1600);
            }

            input.select();
            if (navigator.clipboard && navigator.clipboard.writeText) {
                navigator.clipboard.writeText(input.value).then(done, done);
            } else {
                try {
                    document.execCommand('copy');
                } catch (err) { /* Auswahl bleibt sichtbar — manuelles Kopieren möglich */ }
                done();
            }
        });
    });
})();

// Mentalversagen — Vorprüfung der Dateigröße bei Bild-Uploads
//
// Gibt sofort Rückmeldung, bevor das Formular abgeschickt wird. Die
// verbindliche Prüfung bleibt serverseitig (MediaService) — dieses Modul
// erspart dem Nutzer nur den Umweg über den Server.
(function () {
    'use strict';

    var inputs = Array.prototype.slice.call(
        document.querySelectorAll('input[type="file"][data-max-bytes]'));
    if (inputs.length === 0) {
        return;
    }

    inputs.forEach(function (input) {
        var maxBytes = parseInt(input.getAttribute('data-max-bytes'), 10) || 0;
        var maxLabel = input.getAttribute('data-max-label') || '';
        var hint = input.parentElement
            ? input.parentElement.querySelector('[data-file-hint]')
            : null;
        var defaultHint = hint ? hint.textContent : '';

        function reset() {
            if (hint) {
                hint.textContent = defaultHint;
                hint.classList.remove('text-danger');
            }
            input.setCustomValidity('');
        }

        input.addEventListener('change', function () {
            var file = input.files && input.files[0];
            if (!file) {
                reset();
                return;
            }

            if (maxBytes > 0 && file.size > maxBytes) {
                var sizeMb = (file.size / (1024 * 1024)).toFixed(1);
                var message = 'Das Bild ist zu groß (' + sizeMb + ' MB). Erlaubt sind maximal '
                    + maxLabel + '.';

                if (hint) {
                    hint.textContent = message;
                    hint.classList.add('text-danger');
                }
                input.setCustomValidity(message);
                input.reportValidity();
                return;
            }

            reset();
        });
    });
})();

// Progressive Enhancement: Ein Klick auf eine Aktenkarte der Blogpost-Liste
// öffnet den Beitrag — der frühere "WEITER"-Link war dafür redundant. Echte
// Links und Bedienelemente bleiben unberührt; ohne JavaScript dienen die
// Titel- und Bild-Links als Fallback.
document.addEventListener('click', function (event) {
    if (event.defaultPrevented || event.button !== 0) {
        return;
    }

    var target = event.target;
    if (!(target instanceof Element)) {
        return;
    }

    var card = target.closest('.mv-case');
    if (!card || target.closest('a, button, input, select, textarea, label')) {
        return;
    }

    var link = card.querySelector('.mv-case__title a') || card.querySelector('a');
    if (link) {
        window.location.href = link.href;
    }
});
