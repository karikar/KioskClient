// =============================================================================
// KIOSK TV - az allowlist.json "tv" részének értelmezése
//
// A séma (az admin felület írja):
//   "tv": {
//     "panels": [                                   // 4 elem, a sorrend = osztás
//       { "title": "TippMix", "url": "https://www.tippmix.hu/" },   // 1: bal felső
//       null,                                                     // 2: jobb felső (üres)
//       { "title": "...", "url": "..." },                         // 3: bal alsó
//       { "title": "...", "url": "..." }                          // 4: jobb alsó
//     ]
//   }
//
// Egy panel csak akkor jelenik meg, ha a webcíme az allowlist engedélyezett
// oldalai között van (sites, ahol allowed != false, vagy hidden_urls).
//
// Böngészőben (Tizen, Chromium 69) és Node-ban (teszt) is fut: ES5 szintaxis.
// =============================================================================
(function (root) {
  'use strict';

  var PANEL_COUNT = 4;

  function str(value) {
    return typeof value === 'string' ? value.replace(/^\s+|\s+$/g, '') : '';
  }

  // Összehasonlító kulcs: kisbetűs, a záró perjelek nélkül (mint az admin UI).
  function urlKey(value) {
    return str(value).toLowerCase().replace(/\/+$/, '');
  }

  function isHttpUrl(value) {
    return /^https?:\/\/[^\s"<>\/?#]+/i.test(str(value));
  }

  // Az engedélyezett oldalak: kulcs -> cím.
  function allowedSites(config) {
    var map = {};
    var sites = config && Array.isArray(config.sites) ? config.sites : [];
    var hidden = config && Array.isArray(config.hidden_urls) ? config.hidden_urls : [];
    sites.forEach(function (site) {
      if (!site || typeof site !== 'object' || site.allowed === false) return;
      if (!isHttpUrl(site.url)) return;
      map[urlKey(site.url)] = str(site.title) || str(site.url);
    });
    hidden.forEach(function (item) {
      var url = item && typeof item === 'object' ? item.url : item;
      var title = item && typeof item === 'object' ? str(item.title) : '';
      if (!isHttpUrl(url)) return;
      var key = urlKey(url);
      if (!map[key]) map[key] = title || str(url);
    });
    return map;
  }

  // Mindig PANEL_COUNT elemű tömb; elemenként:
  //   { slot, state: 'ok'|'empty'|'blocked', title, url }
  function resolvePanels(config) {
    var allowed = allowedSites(config);
    var tv = config && config.tv && typeof config.tv === 'object' ? config.tv : {};
    var raw = Array.isArray(tv.panels) ? tv.panels : [];
    var result = [];
    var i;
    for (i = 0; i < PANEL_COUNT; i += 1) {
      var item = raw[i];
      var url = item && typeof item === 'object' ? str(item.url) : str(item);
      var title = item && typeof item === 'object' ? str(item.title) : '';
      if (!url) {
        result.push({ slot: i + 1, state: 'empty', title: '', url: '' });
      } else if (!isHttpUrl(url) || !Object.prototype.hasOwnProperty.call(allowed, urlKey(url))) {
        result.push({ slot: i + 1, state: 'blocked', title: title || url, url: url });
      } else {
        result.push({ slot: i + 1, state: 'ok', title: title || allowed[urlKey(url)], url: url });
      }
    }
    return result;
  }

  // A GitHub lekérdezés gyakorisága (másodperc): az allowlist
  // refresh_interval_seconds értéke, 30 és 86400 között; alapból 300.
  function refreshSeconds(config) {
    var value = config ? config.refresh_interval_seconds : null;
    if (typeof value !== 'number' || !isFinite(value)) return 300;
    return Math.max(30, Math.min(86400, Math.round(value)));
  }

  var api = {
    PANEL_COUNT: PANEL_COUNT,
    urlKey: urlKey,
    allowedSites: allowedSites,
    resolvePanels: resolvePanels,
    refreshSeconds: refreshSeconds
  };

  if (typeof module !== 'undefined' && module.exports) {
    module.exports = api;
  } else {
    root.TvPanels = api;
  }
})(this);
