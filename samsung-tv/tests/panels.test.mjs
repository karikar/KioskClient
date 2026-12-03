// =============================================================================
// A TV app panel-értelmezésének tesztje (Node).
// Használat: node samsung-tv/tests/panels.test.mjs
// =============================================================================
import { createRequire } from 'node:module';
import assert from 'node:assert/strict';

const require = createRequire(import.meta.url);
const tv = require('../js/panels.js');

const config = {
  sites: [
    { title: 'Szerencsejáték', url: 'https://www.szerencsejatek.hu/' },
    { title: 'TippMix', url: 'https://www.tippmix.hu/' },
    { title: 'Tiltott', url: 'https://tiltott.example.org/', allowed: false },
  ],
  hidden_urls: [
    { title: 'OTR', url: 'https://v2.otr.hu/' },
    'https://rejtett.example.org/x',
    'csak-domain.example.org',
  ],
  refresh_interval_seconds: 120,
  tv: {
    panels: [
      { title: 'TippMix', url: 'https://www.tippmix.hu' }, // záró perjel nélkül is egyezik
      null,
      { title: 'Tiltott', url: 'https://tiltott.example.org/' },
      { title: '', url: 'https://rejtett.example.org/x' },
    ],
  },
};

let failed = 0;
function test(name, fn) {
  try {
    fn();
    console.log('  ok   ' + name);
  } catch (err) {
    failed += 1;
    console.log('  FAIL ' + name + ': ' + err.message);
  }
}

test('mindig 4 panel', () => {
  assert.equal(tv.resolvePanels(config).length, 4);
  assert.equal(tv.resolvePanels({}).length, 4);
  assert.equal(tv.resolvePanels(null).length, 4);
});

test('engedélyezett oldal megjelenik a helyén', () => {
  const p = tv.resolvePanels(config);
  assert.deepEqual(p[0], { slot: 1, state: 'ok', title: 'TippMix', url: 'https://www.tippmix.hu' });
  assert.equal(p[1].state, 'empty');
});

test('tiltott (allowed:false) oldal nem jelenik meg', () => {
  assert.equal(tv.resolvePanels(config)[2].state, 'blocked');
});

test('rejtett URL is választható, cím hiányában a webcím', () => {
  const p = tv.resolvePanels(config)[3];
  assert.equal(p.state, 'ok');
  assert.equal(p.title, 'https://rejtett.example.org/x');
});

test('listán nem szereplő vagy nem http cím tiltott', () => {
  const p = tv.resolvePanels({
    sites: config.sites,
    tv: { panels: [{ url: 'https://idegen.example.com/' }, { url: 'javascript:alert(1)' }] },
  });
  assert.equal(p[0].state, 'blocked');
  assert.equal(p[1].state, 'blocked');
});

test('4-nél több panel: a többi elmarad', () => {
  const panels = Array.from({ length: 6 }, () => ({ url: 'https://www.tippmix.hu/' }));
  assert.equal(tv.resolvePanels({ sites: config.sites, tv: { panels } }).length, 4);
});

test('képernyőszám: 1..4, alapból 4; csak ennyi panel', () => {
  assert.equal(tv.screenCount({}), 4);
  assert.equal(tv.screenCount({ tv: { screens: 2 } }), 2);
  assert.equal(tv.screenCount({ tv: { screens: 9 } }), 4);
  assert.equal(tv.screenCount({ tv: { screens: 0 } }), 1);
  assert.equal(tv.screenCount({ tv: { screens: '3' } }), 4);
  const p = tv.resolvePanels({ ...config, tv: { ...config.tv, screens: 3 } });
  assert.equal(p.length, 3);
  assert.equal(p[0].title, 'TippMix');
});

test('hang csak kifejezett true esetén', () => {
  assert.equal(tv.soundEnabled({}), false);
  assert.equal(tv.soundEnabled({ tv: { sound: 'igen' } }), false);
  assert.equal(tv.soundEnabled({ tv: { sound: true } }), true);
});

test('frissítési idő 30..86400, alapból 300', () => {
  assert.equal(tv.refreshSeconds(config), 120);
  assert.equal(tv.refreshSeconds({}), 300);
  assert.equal(tv.refreshSeconds({ refresh_interval_seconds: 5 }), 30);
  assert.equal(tv.refreshSeconds({ refresh_interval_seconds: 'x' }), 300);
});

if (failed) {
  console.log(failed + ' hiba');
  process.exit(1);
}
console.log('Minden TV panel teszt rendben.');
