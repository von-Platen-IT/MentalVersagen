/*
 * MentalVersagen — Anmeldung des Service Workers (App-Betrieb).
 *
 * Warum überhaupt: Chrome zeigt den Installations-Vorschlag nur, wenn ein
 * Service Worker mit fetch-Zehandler registriert ist. Der Service Worker liegt
 * unter /sw.js, damit sein Geltungsbereich die ganze Seite umfasst.
 *
 * Registriert wird erst nach dem Laden — der erste Seitenaufbau soll dadurch
 * nicht warten. Ein Fehlschlag (etwa bei fehlender Verbindung oder im privaten
 * Fenster) darf die Seite nicht stören, deshalb nur eine Notiz in der Konsole.
 */
(function () {
  'use strict';

  if (!('serviceWorker' in navigator)) {
    return;
  }

  window.addEventListener('load', function () {
    navigator.serviceWorker.register('/sw.js', { scope: '/' }).catch(function (fehler) {
      console.warn('Service Worker nicht registriert:', fehler);
    });
  });
})();
