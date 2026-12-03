// =============================================================================
// KIOSK TV - alapbeállítások
//
// Ezek az értékek a TV-n a beállító képernyőn (piros gomb) felülírhatók; a
// felülírt értékeket a TV a saját tárolójában (localStorage) őrzi.
//
// A tokent NE írd ide, ha a csomagot (.wgt) másnak is odaadod: a TV-n add meg.
// Csak olvasási jogú, egyetlen repóra szóló token legyen
// (fine-grained PAT: Contents: Read-only).
// =============================================================================
window.KIOSK_TV_DEFAULTS = {
  owner: 'karikar',
  repo: 'kiosk',
  ref: 'main',
  path: 'allowlist.json',
  token: ''
};
