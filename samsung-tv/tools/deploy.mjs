#!/usr/bin/env node
// =============================================================================
// KIOSK TV - csomagolás, aláírás, telepítés és indítás (Tizen Studio CLI)
//
//   node samsung-tv/tools/deploy.mjs --target tv --ip 192.168.10.50 --profile KarInfoTV
//   node samsung-tv/tools/deploy.mjs --target emulator --vm T-samsung-10.0-x86_64 --profile KarInfoTV
//   node samsung-tv/tools/deploy.mjs --target none --profile KarInfoTV     (csak .wgt készül)
//
// A VS Code "Run and Debug" konfigurációi (.vscode/launch.json) ezt hívják.
// Tizen Studio helye: TIZEN_STUDIO környezeti változó, alapból C:\tizen-studio.
// =============================================================================
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const APP_DIR = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const BUILD_DIR = path.join(APP_DIR, '.buildResult');
const APP_FILES = ['config.xml', 'index.html', 'icon.png', 'css', 'js'];
const APP_ID = 'KioskTvApp.KioskTv';
// A TV oldali telepítő nem bírja a szóközt a fájlnévben, ezért átnevezzük.
const TIZEN_WGT = 'KIOSK TV.wgt';
const WGT_NAME = 'KioskTv.wgt';
const SDB_PORT = 26101;
// Helyi, gitből kizárt (*.token) olvasási token: telepítéskor beépül, így a TV-n
// nem kell beírni. Másik fájl: --token-file, vagy KIOSK_TV_TOKEN környezeti változó.
const DEFAULT_TOKEN_FILE = path.join(APP_DIR, 'github-read.token');
let tokenEmbedded = false;

const STUDIO = process.env.TIZEN_STUDIO || 'C:\\tizen-studio';
const IS_WIN = process.platform === 'win32';
const TIZEN = path.join(STUDIO, 'tools', 'ide', 'bin', IS_WIN ? 'tizen.bat' : 'tizen');
const SDB = path.join(STUDIO, 'tools', IS_WIN ? 'sdb.exe' : 'sdb');
const EM_CLI = path.join(STUDIO, 'tools', 'emulator', 'bin', IS_WIN ? 'em-cli.bat' : 'em-cli');

// ------------------------------------------------------------------ segédek
function parseArgs(argv) {
  const out = {
    target: 'emulator', ip: '', profile: '', vm: 'T-samsung-10.0-x86_64', bootTimeout: 900,
    tokenFile: DEFAULT_TOKEN_FILE, withToken: false
  };
  for (let i = 0; i < argv.length; i += 1) {
    const key = argv[i].replace(/^--/, '');
    const value = argv[i + 1];
    if (key === 'boot-timeout') { out.bootTimeout = Number(value); i += 1; }
    else if (key === 'with-token') out.withToken = true;
    else if (key === 'token-file') { out.tokenFile = path.resolve(value || ''); i += 1; }
    else if (key in out) { out[key] = value || ''; i += 1; }
    else fail(`Ismeretlen kapcsoló: ${argv[i]}`);
  }
  if (!['tv', 'emulator', 'none'].includes(out.target)) fail('A --target értéke: tv | emulator | none');
  if (!out.profile) fail('Add meg az aláíró profilt: --profile <név> (Tizen Certificate Manager)');
  if (out.target === 'tv' && !/^\d{1,3}(\.\d{1,3}){3}$/.test(out.ip)) fail('A TV IP-címe kell: --ip 192.168.x.y');
  return out;
}

function step(text) { console.log(`\n=== ${text}`); }
function fail(text) { console.error(`\nHIBA: ${text}`); process.exit(1); }
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// Windows alatt a .bat fájlokat cmd.exe futtatja; az argumentumokat idézőjelezzük.
function run(cmd, args, { quiet = false, allowFail = false } = {}) {
  const quote = (a) => (/[\s"&|<>^]/.test(a) ? `"${a.replace(/"/g, '""')}"` : a);
  const res = IS_WIN && /\.bat$/i.test(cmd)
    ? spawnSync('cmd.exe', ['/d', '/s', '/c', `"${[cmd, ...args].map(quote).join(' ')}"`],
        { encoding: 'utf8', windowsVerbatimArguments: true })
    : spawnSync(cmd, args, { encoding: 'utf8' });
  const output = `${res.stdout || ''}${res.stderr || ''}`;
  if (!quiet && output.trim()) console.log(output.trim());
  if (res.error) fail(`${cmd} nem indítható: ${res.error.message}`);
  if (res.status !== 0 && !allowFail) fail(`${path.basename(cmd)} ${args[0]} hibakóddal állt le (${res.status}).`);
  return output;
}

function sdbDevices() {
  const out = run(SDB, ['devices'], { quiet: true, allowFail: true });
  return out.split(/\r?\n/).slice(1)
    .map((line) => line.trim().split(/\s+/))
    .filter((p) => p.length >= 2 && p[0])
    .map(([serial, state, name]) => ({ serial, state, name: name || '' }));
}

async function waitForDevice(match, timeoutSec, label) {
  const start = Date.now();
  let last = '';
  while ((Date.now() - start) / 1000 < timeoutSec) {
    const dev = sdbDevices().find(match);
    const state = dev ? dev.state : 'nem látszik';
    if (state !== last) {
      console.log(`  ${Math.round((Date.now() - start) / 1000)} mp: ${label} – ${state}`);
      last = state;
    }
    if (dev && dev.state === 'device') return dev;
    await sleep(3000);
  }
  return null;
}

function emulatorRunning() {
  if (!IS_WIN) return false;
  const out = spawnSync('tasklist', ['/FI', 'IMAGENAME eq emulator-x86_64.exe'], { encoding: 'utf8' }).stdout || '';
  return /emulator-x86_64\.exe/i.test(out);
}

// --------------------------------------------------------------------- lépések
function readToken(file) {
  const fromEnv = (process.env.KIOSK_TV_TOKEN || '').trim();
  if (fromEnv) return { token: fromEnv, source: 'KIOSK_TV_TOKEN környezeti változó' };
  try {
    const token = fs.readFileSync(file, 'utf8').trim();
    if (token) return { token, source: file };
  } catch { /* nincs fájl */ }
  return { token: '', source: '' };
}

// A token csak a build-másolatba kerül (js/settings.js vége), a forrásba soha.
function embedToken(file) {
  const { token, source } = readToken(file);
  if (!token) {
    console.log(`Token nincs beépítve (nincs ${file}); a TV-n kell megadni (piros gomb).`);
    return;
  }
  if (!/^(github_pat_|ghp_)[A-Za-z0-9_]+$/.test(token)) {
    fail(`A token formátuma nem GitHub tokennek tűnik (${source}).`);
  }
  fs.appendFileSync(path.join(BUILD_DIR, 'js', 'settings.js'),
    `
// Telepítéskor beépítve (deploy.mjs) - ne terjeszd ezt a csomagot.
` +
    `window.KIOSK_TV_DEFAULTS.token = ${JSON.stringify(token)};
`);
  tokenEmbedded = true;
  console.log(`Token beépítve a csomagba (forrás: ${source}). Ezt a .wgt-t ne add tovább.`);
}

function build(profile, tokenFile) {
  step(`Csomagolás és aláírás (${profile} profil)`);
  fs.rmSync(BUILD_DIR, { recursive: true, force: true });
  fs.mkdirSync(BUILD_DIR, { recursive: true });
  for (const name of APP_FILES) {
    fs.cpSync(path.join(APP_DIR, name), path.join(BUILD_DIR, name), { recursive: true });
  }
  if (tokenFile) embedToken(tokenFile);
  const out = run(TIZEN, ['package', '-t', 'wgt', '-s', profile, '--', BUILD_DIR], { allowFail: true });
  const built = path.join(BUILD_DIR, TIZEN_WGT);
  const wgt = path.join(BUILD_DIR, WGT_NAME);
  if (fs.existsSync(built)) fs.renameSync(built, wgt);
  // Ismeretlen profilnál a CLI csak figyelmeztet, és ALÁÍRATLAN csomagot készít.
  if (/Not found tizen (author )?signature file/i.test(out)) {
    fs.rmSync(wgt, { force: true });
    fail(`A csomag aláíratlan maradt: a(z) "${profile}" aláíró profil nem található ` +
      '(Tizen Certificate Manager; meglévők: tizen security-profiles list).');
  }
  if (!fs.existsSync(wgt)) {
    fail(/profile/i.test(out)
      ? `A(z) "${profile}" aláíró profil nem található vagy hibás (Tizen Certificate Manager).`
      : 'A .wgt csomag nem készült el, lásd a fenti kimenetet.');
  }
  console.log(`Kész: ${wgt}`);
}

async function connectTv(ip) {
  step(`Csatlakozás a TV-hez (${ip}:${SDB_PORT})`);
  run(SDB, ['connect', `${ip}:${SDB_PORT}`], { allowFail: true });
  const dev = await waitForDevice((d) => d.serial.startsWith(`${ip}:`), 30, 'TV');
  if (!dev) {
    fail('A TV nem érhető el. Ellenőrizd: be van kapcsolva, ugyanazon a hálózaton van, ' +
      'a Developer mode be van kapcsolva (Alkalmazások → 1 2 3 4 5), és a Host PC IP ennek a gépnek a címe; ' +
      'a beállítás után a TV-t ki-be kell kapcsolni.');
  }
  return dev.serial;
}

async function startEmulator(vm, timeoutSec) {
  step(`Emulátor (${vm})`);
  let dev = sdbDevices().find((d) => d.serial.startsWith('emulator-') && d.state === 'device');
  if (dev) {
    console.log(`Már fut: ${dev.serial} ${dev.name}`);
    return dev.serial;
  }
  if (!emulatorRunning()) {
    console.log('Indítás… (külön ablakban nyílik meg; NE zárd be, és ne nyomd meg a bekapcsológombját)');
    run(EM_CLI, ['launch', '-n', vm]);
  } else {
    console.log('Az emulátor folyamat már fut, a bootolásra várok.');
  }
  console.log(`Várakozás a bootolásra (legfeljebb ${timeoutSec} mp)…`);
  dev = await waitForDevice((d) => d.serial.startsWith('emulator-'), timeoutSec, 'emulátor');
  if (dev) {
    // A megjelenés után a webes futtatókörnyezet még töltődik.
    console.log('Az emulátor elérhető; 15 mp várakozás a webes futtatókörnyezetre…');
    await sleep(15000);
  }
  if (!dev) {
    const klog = path.join(process.env.SystemDrive || 'C:', '\\tizen-studio-data', 'emulator', 'vms', vm, 'logs', 'emulator.klog');
    let hint = '';
    try {
      if (/recovery failed|Dropping you to a shell/.test(fs.readFileSync(klog, 'utf8'))) {
        hint = ' A VM lemezképe sérült (a kernelnapló szerint nem tud bootolni) – ' +
          'az Emulator Managerben hozd létre újra, vagy válassz másik VM-et.';
      }
    } catch { /* nincs napló */ }
    fail(`Az emulátor nem állt fel időben.${hint}`);
  }
  return dev.serial;
}

function install(serial) {
  step(`Telepítés (${serial})`);
  const out = run(TIZEN, ['install', '-n', WGT_NAME, '-s', serial, '--', BUILD_DIR], { allowFail: true });
  if (!/successfully installed|Installed the package/i.test(out)) {
    let hint = '';
    if (/certificate|signature|-12|author|distributor/i.test(out)) {
      hint = ' Aláírási hiba: a TV DUID-ja nincs benne a tanúsítványban, vagy nem a megfelelő ' +
        'profillal készült a csomag (TV: Samsung TV profil, emulátor: emulátoros profil).';
    }
    fail(`A telepítés nem sikerült.${hint}`);
  }
}

function launch(serial) {
  step('Indítás');
  const out = run(TIZEN, ['run', '-p', APP_ID, '-s', serial], { allowFail: true });
  if (/fail|error/i.test(out) && !/launched/i.test(out)) fail('Az alkalmazás nem indult el.');
  console.log(tokenEmbedded
    ? '\nA KIOSK TV fut, a token beépítve: az osztások maguktól betöltődnek ' +
      '(piros gomb = beállítások, zöld = azonnali frissítés).'
    : '\nA KIOSK TV fut. Első indításkor a beállító képernyőn add meg a GitHub tokent ' +
      '(vagy tedd a samsung-tv/github-read.token fájlba, és telepítsd újra).');
}

// ----------------------------------------------------------------------- fő
const opts = parseArgs(process.argv.slice(2));
for (const tool of [TIZEN, SDB]) {
  if (!fs.existsSync(tool)) fail(`Nem található: ${tool} (állítsd be a TIZEN_STUDIO változót).`);
}
// A "csak csomag" (továbbadható) .wgt-be nem kerül token, kivéve --with-token
// esetén (saját TV-re kézzel telepítendő csomag).
build(opts.profile, opts.target === 'none' && !opts.withToken ? '' : opts.tokenFile);
if (opts.target !== 'none') {
  const serial = opts.target === 'tv'
    ? await connectTv(opts.ip)
    : await startEmulator(opts.vm, opts.bootTimeout);
  install(serial);
  launch(serial);
}
