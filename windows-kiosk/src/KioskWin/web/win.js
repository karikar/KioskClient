/* KIOSK Windows - a helyi oldalak és a Windows-alkalmazás összekötése.
   A PIN-ablak és a feloldás natív (WebView2 postMessage), nincs helyi
   admin-szolgáltatás, mint a Debian kioskon. */
(function () {
  'use strict';

  var webview = window.chrome && window.chrome.webview;
  if (!webview) return;

  function post(message) {
    webview.postMessage(message);
  }

  // Elkapó fázisban fut, így megelőzi a clock.js csempe-kezelőjét.
  document.addEventListener('click', function (event) {
    var el = event.target;
    if (!el || !el.closest) return;

    var blocked = el.closest('a.tile-blocked');
    if (blocked) {
      event.preventDefault();
      event.stopImmediatePropagation();
      post({ type: 'unlock', target: blocked.getAttribute('data-url') || blocked.href });
      return;
    }
    if (el.closest('#unlock-btn')) {
      event.preventDefault();
      post({ type: 'unlock' });
      return;
    }
    if (el.closest('#lock-btn')) {
      event.preventDefault();
      post({ type: 'lock' });
      return;
    }
    var action = el.closest('[data-kiosk-action]');
    if (action) {
      event.preventDefault();
      post({ type: action.getAttribute('data-kiosk-action'), target: action.getAttribute('data-target') || '' });
    }
  }, true);

  var toastTimer = null;
  webview.addEventListener('message', function (event) {
    var data = event.data;
    if (!data || data.type !== 'toast') return;
    var toast = document.getElementById('unlock-toast');
    if (!toast) return;
    toast.textContent = String(data.text || '');
    toast.hidden = false;
    if (toastTimer) clearTimeout(toastTimer);
    toastTimer = setTimeout(function () { toast.hidden = true; }, 8000);
  });
})();
