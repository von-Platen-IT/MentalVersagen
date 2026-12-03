/*
 * MentalVersagen — Service Worker
 *
 * Zweck: die Seite als App installierbar machen (Chrome zeigt den
 * Installations-Vorschlag nur mit einem Service Worker mit fetch-Zehandler) und
 * bei fehlender Verbindung eine eigene Seite zeigen.
 *
 * Grundsatz: Seiten werden NICHT zwischengespeichert. Beitraege und die
 * KI-Kennzeichnung muessen frisch sein, und angemeldete Ansichten gehoeren
 * nicht in einen gemeinsamen Speicher. Nur unveraenderliche Dateien (Bilder,
 * Schriften, CSS, JS) liegen im Speicher, Seiten gehen immer ans Netz.
 *
 * Bei jeder Aenderung an dieser Datei CACHE hochzaehlen (mv-1 -> mv-2), damit
 * alte Dateien aus dem Speicher verschwinden.
 */
'use strict';

const CACHE = 'mv-1';
const OFFLINE_URL = '/offline.html';
const VORRAT = [
  OFFLINE_URL,
  '/favicon.svg',
  '/favicon-32x32.png',
  '/icon-192.png',
  '/apple-touch-icon.png',
  '/site.webmanifest'
];

// Endungen, die unveraenderlich sind und deshalb aus dem Speicher kommen duerfen.
const UNVERAENDERLICH = /\.(?:css|js|mjs|png|jpe?g|webp|avif|gif|svg|ico|woff2?|ttf|webmanifest)$/i;

self.addEventListener('install', (event) => {
  event.waitUntil((async () => {
    const cache = await caches.open(CACHE);
    // Einzeln statt addAll: eine fehlende Datei darf die Installation nicht kippen.
    await Promise.all(VORRAT.map(async (url) => {
      try {
        await cache.add(new Request(url, { cache: 'reload' }));
      } catch (fehler) {
        /* Datei fehlt — Installation trotzdem fortsetzen */
      }
    }));
    await self.skipWaiting();
  })());
});

self.addEventListener('activate', (event) => {
  event.waitUntil((async () => {
    const namen = await caches.keys();
    await Promise.all(namen.filter((n) => n !== CACHE).map((n) => caches.delete(n)));
    await self.clients.claim();
  })());
});

self.addEventListener('fetch', (event) => {
  const anfrage = event.request;
  if (anfrage.method !== 'GET') return;

  const ziel = new URL(anfrage.url);

  // Seitenaufrufe: immer ans Netz, bei Ausfall die eigene Offline-Seite.
  if (anfrage.mode === 'navigate') {
    event.respondWith((async () => {
      try {
        return await fetch(anfrage);
      } catch (fehler) {
        const cache = await caches.open(CACHE);
        const ersatz = await cache.match(OFFLINE_URL);
        return ersatz || Response.error();
      }
    })());
    return;
  }

  const eigeneHerkunft = ziel.origin === self.location.origin;
  const schrift = ziel.hostname === 'fonts.gstatic.com' || ziel.hostname === 'fonts.googleapis.com';

  if (!eigeneHerkunft && !schrift) return;
  // Eigene Adressen nur, wenn sie unter die Endungsliste fallen — /api/ und
  // alles andere geht unberuehrt ans Netz.
  if (eigeneHerkunft && !UNVERAENDERLICH.test(ziel.pathname)) return;

  // Erst aus dem Speicher, im Hintergrund auffrischen (stale-while-revalidate).
  event.respondWith((async () => {
    const cache = await caches.open(CACHE);
    const treffer = await cache.match(anfrage);

    const ausdemNetz = fetch(anfrage).then(async (antwort) => {
      if (antwort && (antwort.ok || antwort.type === 'opaque')) {
        try {
          await cache.put(anfrage, antwort.clone());
        } catch (fehler) {
          /* Speicher voll oder Antwort nicht speicherbar — kein Beinbruch */
        }
      }
      return antwort;
    }).catch(() => null);

    if (treffer) {
      ausdemNetz.catch(() => {});
      return treffer;
    }
    const frisch = await ausdemNetz;
    if (frisch) return frisch;
    return Response.error();
  })());
});
