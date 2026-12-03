// =============================================================================
// KIOSK TV - négyosztásos kijelző (Samsung Tizen web app)
//
// A GitHubon tárolt allowlist.json "tv.panels" listáját olvassa, és a képernyőt
// 2x2 egyenlő részre osztva megjeleníti a kiválasztott weboldalakat:
//   1 = bal felső, 2 = jobb felső, 3 = bal alsó, 4 = jobb alsó.
//
// Távirányító:
//   piros (A)  - beállítások (GitHub repó, token)
//   zöld (B)   - azonnali frissítés (lista újraolvasása, panelek újratöltése)
//   Vissza     - beállításokból kilépés; a fő képernyőn kilépés az appból
// =============================================================================
(function () {
  'use strict';

  var SETTINGS_KEY = 'kioskTv.settings';
  var CACHE_KEY = 'kioskTv.lastConfig';
  var FETCH_TIMEOUT_MS = 20000;
  var RETRY_SECONDS = 60;

  var KEY = {
    BACK: 10009,
    RED: 403,
    GREEN: 404,
    ENTER: 13,
    UP: 38,
    DOWN: 40,
    ESC: 27,
    F2: 113,
    F5: 116
  };

  var $ = function (id) { return document.getElementById(id); };
  var panelEls = [];
  var currentUrls = ['', '', '', ''];
  var timer = null;
  var settings = loadSettings();

  // ---------------------------------------------------------------- beállítás
  function loadSettings() {
    var defaults = window.KIOSK_TV_DEFAULTS || {};
    var stored = {};
    try {
      stored = JSON.parse(window.localStorage.getItem(SETTINGS_KEY) || '{}') || {};
    } catch (e) {
      stored = {};
    }
    var result = {};
    ['owner', 'repo', 'ref', 'path', 'token'].forEach(function (name) {
      var value = typeof stored[name] === 'string' ? stored[name] : defaults[name];
      result[name] = typeof value === 'string' ? value.trim() : '';
    });
    if (!result.ref) result.ref = 'main';
    if (!result.path) result.path = 'allowlist.json';
    return result;
  }

  function saveSettings(next) {
    settings = next;
    try {
      window.localStorage.setItem(SETTINGS_KEY, JSON.stringify(next));
    } catch (e) { /* a TV tárolója tele: a beállítás csak ebben a futásban él */ }
  }

  function settingsOpen() {
    return !$('settings').hidden;
  }

  function openSettings(message) {
    $('set-owner').value = settings.owner;
    $('set-repo').value = settings.repo;
    $('set-ref').value = settings.ref;
    $('set-path').value = settings.path;
    $('set-token').value = settings.token;
    $('settings-msg').textContent = message || '';
    $('settings').hidden = false;
    $('set-owner').focus();
  }

  function closeSettings() {
    $('settings').hidden = true;
    if (document.activeElement) document.activeElement.blur();
    window.focus();
  }

  function submitSettings(event) {
    if (event) event.preventDefault();
    var next = {
      owner: $('set-owner').value.trim(),
      repo: $('set-repo').value.trim(),
      ref: $('set-ref').value.trim() || 'main',
      path: $('set-path').value.trim().replace(/^\/+/, '') || 'allowlist.json',
      token: $('set-token').value.trim()
    };
    if (!next.owner || !next.repo) {
      $('settings-msg').textContent = 'A tulajdonos és a repó megadása kötelező.';
      return;
    }
    saveSettings(next);
    closeSettings();
    refresh(true);
  }

  // A távirányítóval fel/le lépkedés a beállítások mezői között.
  function moveFocus(step) {
    var items = Array.prototype.slice.call(
      $('settings').querySelectorAll('input, button')
    );
    var index = items.indexOf(document.activeElement);
    var next = items[(index + step + items.length) % items.length];
    if (next) next.focus();
  }

  // ------------------------------------------------------------------- panelek
  function buildPanels() {
    var grid = $('grid');
    var i;
    for (i = 0; i < 4; i += 1) {
      var panel = document.createElement('div');
      panel.className = 'panel';

      var info = document.createElement('div');
      info.className = 'panel-info';
      var num = document.createElement('div');
      num.className = 'panel-num';
      num.textContent = String(i + 1);
      var title = document.createElement('div');
      title.className = 'panel-title';
      var note = document.createElement('div');
      note.className = 'panel-note';
      info.appendChild(num);
      info.appendChild(title);
      info.appendChild(note);

      var frame = document.createElement('iframe');
      frame.className = 'panel-frame';
      frame.setAttribute('tabindex', '-1');
      frame.setAttribute('scrolling', 'no');
      frame.setAttribute('allow', 'autoplay; fullscreen');
      frame.setAttribute('referrerpolicy', 'no-referrer-when-downgrade');
      frame.hidden = true;

      panel.appendChild(info);
      panel.appendChild(frame);
      grid.appendChild(panel);
      panelEls.push({ root: panel, title: title, note: note, frame: frame });
    }
  }

  function showPanels(config, forceReload) {
    var panels = window.TvPanels.resolvePanels(config);
    panels.forEach(function (panel, index) {
      var el = panelEls[index];
      el.title.textContent = panel.title || '';
      el.root.className = 'panel panel-' + panel.state;
      if (panel.state === 'ok') {
        el.note.textContent = 'Betöltés…';
        if (forceReload || currentUrls[index] !== panel.url) {
          currentUrls[index] = panel.url;
          el.frame.hidden = false;
          el.frame.src = panel.url;
        }
      } else {
        currentUrls[index] = '';
        el.frame.hidden = true;
        el.frame.src = 'about:blank';
        el.note.textContent = panel.state === 'empty'
          ? 'Nincs kiválasztott oldal'
          : 'Nem engedélyezett oldal – ellenőrizd az admin felületen';
      }
    });
  }

  // ------------------------------------------------------------- GitHub olvasás
  function apiUrl() {
    return 'https://api.github.com/repos/' +
      encodeURIComponent(settings.owner) + '/' +
      encodeURIComponent(settings.repo) + '/contents/' +
      settings.path.split('/').map(encodeURIComponent).join('/') +
      '?ref=' + encodeURIComponent(settings.ref);
  }

  function fetchConfig(done) {
    var xhr = new XMLHttpRequest();
    xhr.open('GET', apiUrl(), true);
    xhr.timeout = FETCH_TIMEOUT_MS;
    // A "raw" médiatípus a fájl nyers tartalmát adja (nem base64-et).
    xhr.setRequestHeader('Accept', 'application/vnd.github.raw+json');
    if (settings.token) xhr.setRequestHeader('Authorization', 'Bearer ' + settings.token);
    xhr.onload = function () {
      if (xhr.status !== 200) {
        done({ status: xhr.status, message: 'GitHub HTTP ' + xhr.status });
        return;
      }
      var config;
      try {
        config = JSON.parse(xhr.responseText);
      } catch (e) {
        done({ status: 0, message: 'Az allowlist.json nem érvényes JSON.' });
        return;
      }
      if (!config || typeof config !== 'object') {
        done({ status: 0, message: 'Az allowlist.json nem objektum.' });
        return;
      }
      done(null, config);
    };
    xhr.onerror = function () { done({ status: 0, message: 'Nincs hálózat vagy a GitHub nem érhető el.' }); };
    xhr.ontimeout = function () { done({ status: 0, message: 'A GitHub nem válaszolt időben.' }); };
    xhr.send();
  }

  function setStatus(text) {
    var el = $('status');
    el.textContent = text || '';
    el.hidden = !text;
  }

  function schedule(seconds) {
    if (timer) window.clearTimeout(timer);
    timer = window.setTimeout(function () { refresh(false); }, seconds * 1000);
  }

  function cachedConfig() {
    try {
      return JSON.parse(window.localStorage.getItem(CACHE_KEY) || 'null');
    } catch (e) {
      return null;
    }
  }

  function refresh(forceReload) {
    if (!settings.owner || !settings.repo) {
      openSettings('Add meg, melyik GitHub repóból olvassa a TV az allowlist.json fájlt.');
      return;
    }
    fetchConfig(function (err, config) {
      if (err) {
        var auth = err.status === 401 || err.status === 403 || err.status === 404;
        setStatus('Frissítési hiba: ' + err.message +
          (auth ? ' (token / repó / útvonal?)' : '') + ' – az utolsó lista látható.');
        if (!cachedConfig() && auth && !settingsOpen()) {
          openSettings('A GitHub elutasította a kérést (HTTP ' + err.status +
            '). Ellenőrizd a repót és a tokent.');
        }
        schedule(RETRY_SECONDS);
        return;
      }
      setStatus('');
      try {
        window.localStorage.setItem(CACHE_KEY, JSON.stringify(config));
      } catch (e) { /* nincs hely: csak a gyorsítótár marad el */ }
      showPanels(config, forceReload);
      schedule(window.TvPanels.refreshSeconds(config));
    });
  }

  // --------------------------------------------------------------- távirányító
  function registerKeys() {
    try {
      window.tizen.tvinputdevice.registerKey('ColorF0Red');
      window.tizen.tvinputdevice.registerKey('ColorF1Green');
    } catch (e) { /* böngészőben (nem TV-n) nincs tizen API */ }
  }

  function exitApp() {
    try {
      window.tizen.application.getCurrentApplication().exit();
    } catch (e) { /* böngészőben nincs mit bezárni */ }
  }

  function onKey(event) {
    var code = event.keyCode;
    if (settingsOpen()) {
      if (code === KEY.BACK || code === KEY.ESC) {
        event.preventDefault();
        closeSettings();
      } else if (code === KEY.UP || code === KEY.DOWN) {
        event.preventDefault();
        moveFocus(code === KEY.UP ? -1 : 1);
      }
      return;
    }
    if (code === KEY.RED || code === KEY.F2) {
      event.preventDefault();
      openSettings('');
    } else if (code === KEY.GREEN || code === KEY.F5) {
      event.preventDefault();
      setStatus('Frissítés…');
      refresh(true);
    } else if (code === KEY.BACK) {
      event.preventDefault();
      exitApp();
    }
  }

  function keepScreenOn() {
    try {
      window.webapis.appcommon.setScreenSaver(
        window.webapis.appcommon.AppCommonScreenSaverState.SCREEN_SAVER_OFF
      );
    } catch (e) { /* régebbi firmware / böngésző: nincs képernyővédő API */ }
  }

  // ------------------------------------------------------------------- indulás
  function start() {
    buildPanels();
    registerKeys();
    keepScreenOn();
    document.addEventListener('keydown', onKey);
    $('settings-form').addEventListener('submit', submitSettings);
    $('set-cancel').addEventListener('click', closeSettings);

    // A beágyazott oldal ne vigye el a fókuszt (különben a távirányító
    // gombjai nem a mi alkalmazásunkhoz érkeznek).
    window.addEventListener('blur', function () {
      if (settingsOpen()) return;
      window.setTimeout(function () {
        var active = document.activeElement;
        if (active && active.tagName === 'IFRAME') active.blur();
        window.focus();
      }, 0);
    });

    var cached = cachedConfig();
    if (cached) showPanels(cached, false);
    refresh(false);
  }

  if (document.readyState === 'loading') {
    document.addEventListener('DOMContentLoaded', start);
  } else {
    start();
  }
})();
