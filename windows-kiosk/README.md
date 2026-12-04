# KIOSK Windowsra – böngésző-kiosk WebView2-vel

A [Debian kiosk](../debian-kiosk/README.md) Windowsos változata: egyetlen,
teljes képernyős böngészőablak (Microsoft Edge WebView2), amely **ugyanazt a
GitHubon tárolt `allowlist.json`-t** használja, mint a Debian kioskok és a
Samsung TV. A kezdőlap, a dokumentumlista és a téma is ugyanaz.

![Kezdőlap](../debian-kiosk/docs/kezdolap.png)

---

## Mit tud

| Debian kiosk | Windows megfelelő |
|---|---|
| cage + Firefox ESR, végtelen ciklus | `KioskClient.exe` felügyelő folyamat: a böngészőt bezárás/összeomlás után újraindítja |
| `kiosk-sync.sh` 10 percenként | beépített szinkron (alapból 10 perc), hibánál a korábbi lista marad |
| tinyproxy allowlist (domain szint) | WebView2 kérésszűrés, ugyanazokkal a szabályokkal (`example.com` = apex + aldomainek, `*.example.com` = csak aldomainek) |
| kezdőlap csempékkel, óra, névnap | ugyanaz a `style.css`, `clock.js`, `theme.js` |
| Vissza / Előre / ⌂ Kezdőlap + könyvjelzők | felső sáv: Vissza, Előre, Kezdőlap, **Engedélyezett oldalak ▾**, Frissítés |
| PIN-es szabad böngészés (15 perc) + lakat | ugyanígy; a felső sávban visszaszámláló és **Lezárás** gomb |
| látható, de tiltott oldal (`allowed: false`) | csempe **PIN** jelvénnyel, kattintásra PIN-ablak |
| Ctrl+Alt+A admin (PIN) | Ctrl+Alt+A → PIN → helyi beállítások + **Tartalom szerkesztése…** (ugyanaz a webes admin, lásd lent) |
| Helyi dokumentumok | `C:\ProgramData\KioskClient\docs`: PDF, kép, videó, hang a beépített nézőben |
| Dokumentum-beérkező (`inbox`) + Office → PDF | `C:\ProgramData\KioskClient\inbox`; Office-fájlokhoz LibreOffice kell |
| USB-import (kézi / automatikus) | cserélhető meghajtók, ugyanazzal a kezelőfelülettel; biztonságos eltávolítás |
| nincs menü, címsor, jobb klikk, fejlesztői eszköz | ugyanígy; új ablak helyett ugyanabban a nézetben nyílik; letöltés tiltva |
| `kiosk-update.timer` önfrissítés GitHub Release-ből | `KioskClient-Update` ütemezett feladat (SYSTEM, óránként), lásd [Önfrissítés](#önfrissítés) |

Mindkét allowlist-séma (örökölt és `sites`) működik, a `hidden_urls`,
`extra_domains`, `allowed: false` mezőkkel együtt. A normalizálás a
`debian-kiosk/lib/allowlist.jq` pontos C# megfelelője, ugyanazokkal a
tesztesetekkel.

---

## Követelmények

- Windows 10 (1809+) vagy Windows 11, 64 bit
- **Microsoft Edge WebView2 Runtime** – Windows 11-en gyárilag megvan;
  Windows 10-en: <https://go.microsoft.com/fwlink/p/?LinkId=2124703>
- .NET **nem** kell (a kiadott csomag önálló)

---

## Telepítés

1. Töltsd le a [Releases](../../../releases) oldalról a
   `KioskClient-windows-<verzió>.zip`-et, és csomagold ki.
2. Rendszergazdai PowerShellben:

   ```powershell
   powershell -ExecutionPolicy Bypass -File .\install.ps1 -KioskUser kiosk
   ```

   - `-KioskUser kiosk`: csak a `kiosk` felhasználó bejelentkezésekor indul
     (ajánlott; elhagyva minden felhasználónál indul);
   - `-NoAutostart`: nincs automatikus indítás, csak Start menüből;
   - `-UpdateWindow 02-05`: az automatikus frissítés csak 02:00–04:59 között
     települ; `-NoUpdate`: csak kérésre frissül; `-UpdateIntervalMinutes 60`.

3. Első induláskor a beállító ablak kéri:
   - GitHub **tulajdonos / repó / ág / fájl** (alapból
     `karikar` / `kiosk` / `main` / `allowlist.json`);
   - **token** (privát repóhoz): fine-grained PAT, csak erre a repóra,
     `Contents: Read-only` – ugyanaz a fajta, mint a Debian kiosk olvasási tokenje;
   - **admin PIN** (4–8 számjegy).

   A **Szinkron most** gombbal azonnal kipróbálható a beállítás.

Frissítés: magától történik (lásd [Önfrissítés](#önfrissítés)); kézzel az új
csomagból ugyanígy futtasd az `install.ps1`-et. A beállítások megmaradnak.

> Az **1.7.0** még nem tud magától frissíteni: az önfrissítést tartalmazó
> verziót egyszer kézzel kell feltenni (`install.ps1`), utána már automatikus.

Eltávolítás: `.\uninstall.ps1` (az adatokkal együtt: `.\uninstall.ps1 -Purge`).

### Hol mi van

| Hely | Tartalom |
|---|---|
| `C:\Program Files\KioskClient\` | a program |
| `C:\Program Files\KioskClient\update.json` | önfrissítés forrása és ütemezése (csak rendszergazda írhatja) |
| `C:\ProgramData\KioskClient\state\update-status.json` | az utolsó frissítés-ellenőrzés eredménye |
| `C:\ProgramData\KioskClient\config.json` | beállítások; a token DPAPI-val titkosítva, a PIN sózott PBKDF2-hash |
| `C:\ProgramData\KioskClient\state\allowlist.json` | a legutóbbi érvényes (normalizált) lista |
| `C:\ProgramData\KioskClient\docs\` | helyi dokumentumok |
| `C:\ProgramData\KioskClient\inbox\` | beérkező dokumentumok (feldolgozás után → `docs`, hibásak → `inbox\processed`) |
| `C:\ProgramData\KioskClient\logs\kiosk.log` | napló |
| `%LOCALAPPDATA%\KioskClient\WebView2\` | böngészőprofil (sütik, téma), felhasználónként |

---

## Admin felület (Ctrl+Alt+A)

PIN után:

- megjelenített név, szinkron gyakorisága, PIN-es feloldás hossza;
- **Kiosk mód** ki/be (teljes képernyő, mindig felül, rendszerbillentyűk
  tiltása) – kikapcsolva normál ablakban fut, teszteléshez;
- **Csak az engedélyezett domainek** – kikapcsolva nincs szűrés;
- GitHub forrás és token, PIN csere;
- **Írásjogú token** (`Contents: Read and write`) – a tartalom mentéséhez;
- **Tartalom szerkesztése…** – lásd lent;
- **Szinkron most**, állapot (utolsó szinkron, betöltött oldalak száma);
- **Programfrissítés**: telepített verzió, utolsó ellenőrzés eredménye,
  **Frissítés keresése** és **Frissítés most**;
- **Kilépés a kioskból**, **Windows újraindítása**, **Leállítás**.

Az admin a Start menü **KIOSK admin** parancsikonjával (`KioskClient.exe
--admin`) is megnyitható, a kiosk futása nélkül.

### Tartalom szerkesztése

A **Tartalom szerkesztése…** gomb a Debian kiosk admin felületét
(`debian-kiosk/web/admin.html`, a programba ágyazva) nyitja meg egy külön
WebView2 ablakban; a PIN-t nem kéri újra. Ugyanaz minden lehetőség:

- oldalak, kezdőlap-csempék, `allowed: false`, extra domainek, rejtett URL-ek,
  **domain-felderítés** (az oldal által betöltött külső domainek), TV panelek;
- **Mentés a GitHubra** – ellenőrzés + normalizálás (a Python változattal
  bájtra azonos kimenet), majd commit a beállított ágra, utána azonnali szinkron.
  Ehhez **írásjogú token** kell (fine-grained PAT, csak erre a repóra,
  `Contents: Read and write`); az olvasási token maradhat csak olvasó;
- **Dokumentumok**: lista, törlés, a beérkező mappa feldolgozása;
- **USB**: meghajtók és fájlok böngészése, importálás, automatikus import
  mód, biztonságos eltávolítás;
- **Programfrissítés**, **újraindítás / leállítás**, téma.

Eltérések a Debian kiosktól:

- a *képernyőfelbontás* mezőt a Windows-kliens nem alkalmazza (a Windows
  kijelzőbeállítása marad);
- a *frissítési időköz* helyett a helyi **Szinkron (perc)** beállítás számít;
- Word/Excel/PowerPoint → PDF átalakításhoz a **LibreOffice** legyen
  telepítve (`soffice.exe`); nélküle csak a PDF, kép, videó, hang kerül át.

---

## Önfrissítés

A Debian `kiosk-update.sh` megfelelője. Az `install.ps1` létrehoz egy
**`KioskClient-Update`** ütemezett feladatot, ami **SYSTEM**-ként fut (a
`Program Files` mappát a kiosk felhasználó nem írhatja): indítás után 10
perccel, majd óránként.

```
GitHub: v1.8.0 tag ──▶ release workflow ──▶ Release: KioskClient-windows-1.8.0.zip (+ .sha256)
                                                       │
  KioskClient-Update (SYSTEM, óránként) ──▶ releases/latest
     1. újabb, mint a telepített?                       (nem → kilép)
     2. karbantartási ablakban vagyunk?                 (nem → csak jelzi: elérhető)
     3. letöltés a programmappába + SHA-256 + az exe verziója egyezik?
     4. fájlcsere; hiba esetén minden visszaáll, a hibás verziót megjegyzi
     5. a böngésző kilép, a felügyelő már az új exe-t indítja (pár mp)
```

- Csak a `releases/latest` számít: **draft** és **pre-release** kiadást nem
  telepít, és **visszalépni** sem fog.
- Csak `.sha256`-tal ellátott csomagot fogad el (a release workflow készíti).
- A frissítés **forrása** (`update.json`) a programmappában van, nem a
  felhasználók által írható adatmappában – így a kiosk felhasználó nem
  irányíthatja át a SYSTEM-ként futó frissítőt saját csomagra. A letöltés és a
  kicsomagolás is a programmappán belül (`_update\`) történik.
- A frissítő nem a lecserélendő exe-ből fut: bemásolja magát a
  `_update\runner\` mappába, és onnan dolgozik.
- **Azonnali frissítés:** Ctrl+Alt+A → PIN → **Frissítés most** (a
  karbantartási ablakot nem várja meg, és a korábban hibásnak jelölt verziót
  is újrapróbálja). A gomb a SYSTEM feladatot indítja; ezt az `install.ps1`
  engedi meg a bejelentkezett felhasználóknak (módosítani nem tudják).
- Napló: `C:\ProgramData\KioskClient\logs\kiosk.log`; kézzel (rendszergazdaként):
  `schtasks /Run /TN KioskClient-Update`, vagy
  `"C:\Program Files\KioskClient\KioskClient.exe" --self-update --force`.
- Kikapcsolás: `install.ps1 -NoUpdate` (a „Frissítés most” gomb ettől még működik).

---

## Kiosk zár – mire képes és mire nem

A program kiosk módban:

- keret nélküli, teljes képernyős, mindig felül lévő ablak;
- elnyeli a **Windows-gombot**, **Alt+Tab**, **Alt+Esc**, **Ctrl+Esc**,
  **Ctrl+Shift+Esc**, **Alt+F4** billentyűket;
- bezárás/összeomlás után 2 mp-en belül újraindul (sűrű hibánál 30 mp);
- csak az admin **Kilépés** gombja állítja le.

A **Ctrl+Alt+Del** képernyőt egy alkalmazás nem tilthatja le. Éles üzemben
ezért ajánlott:

1. **Külön, korlátozott (nem rendszergazda) helyi fiók** a kiosknak, automatikus
   bejelentkezéssel (`netplwiz`, vagy a Sysinternals *Autologon*).
2. Csoportházirend (`gpedit.msc`) → Felhasználó konfigurációja → Felügyeleti
   sablonok → Rendszer → **Ctrl+Alt+Del beállítások**: a Feladatkezelő, a
   Zárolás, a Jelszócsere és a Kijelentkezés eltávolítása.
3. Erősebb zárhoz (Windows 10/11 Pro, Enterprise, Education):
   **Shell Launcher** (az Intéző helyett a `KioskClient.exe` a héj) vagy
   **Hozzárendelt hozzáférés** (*Assigned Access*, több alkalmazásos kiosk).
4. Energiagazdálkodás: alvás és képernyő kikapcsolása → *Soha*.

---

## Hálózati szűrés – korlátok

A szűrés a WebView2-ben történik, nem rendszerszintű proxyval:

- a lapnavigációt, az iframe-eket és a kéréseket (kép, script, CSS, XHR,
  fetch) **domain szinten** szűri – mint a Debian proxy, útvonalra nem;
- a nem engedélyezett címre navigálva magyar „Ez az oldal nem érhető el”
  oldal jön, rajta **Megnyitás PIN-nel** gombbal;
- a **WebSocket** kapcsolatokat a WebView2 kérésszűrője nem látja; ha ez
  számít, a Windows tűzfal vagy egy hálózati proxy is kell;
- ha egy oldal képe/fontja nem tölt be, a CDN domaint vedd fel az
  `extra_domains` közé (ugyanúgy, mint a Debian kiosknál).

Nincs `X-Frame-Options` gond: a kiosk teljes lapként nyitja meg az oldalakat.

---

## Fejlesztés

**VS Code – Run and Debug** (a C# és a PowerShell bővítmény kell hozzá):

| Konfiguráció | Mire |
|---|---|
| 🧪 KIOSK Windows: tesztek | az összes xUnit teszt (`tools/test.ps1`) |
| 🪟 KIOSK Windows: futtatás ablakban (teszt adatmappával) | C# hibakeresővel, felügyelő nélkül |
| 🪟 KIOSK Windows: felügyelővel (újraindítás teszt) | felügyelő + böngésző; a böngésző külön folyamat, a hibakereső a felügyelőhöz csatlakozik |
| ⚙️ KIOSK Windows: admin felület (teszt adatmappával) | csak az admin beállítások |
| 📦 KIOSK Windows: kiadási csomag (.zip) készítése | `windows-kiosk/dist/` |

A futtató konfigurációk a `windows-kiosk/.kiosk-teszt` adatmappát használják
(gitből kizárva), és `KIOSK_WINDOWED=1` miatt mindig **ablakban** futnak:
nincs teljes képernyő és nincs billentyűzár, a mentett Kiosk mód beállítástól
függetlenül. Build és teszt feladatként is elérhető: *Terminal → Run Task…*
(`windows-kiosk: build`, `windows-kiosk: tesztek`).

Parancssorból:

```powershell
cd windows-kiosk
dotnet test KioskWin.slnx                                    # tesztek
dotnet run --project src/KioskWin -- --no-watchdog           # futtatás felügyelő nélkül
$env:KIOSK_HOME = "$env:TEMP\kiosk-teszt"                    # külön adatmappa teszthez
```

Kapcsolók: `--no-watchdog` (csak a böngésző), `--admin` (csak a beállítások),
`--self-update [--force]` (önfrissítés; csak `update.json` mellett csinál bármit).
Teszteléshez kapcsold ki az adminban a **Kiosk mód**ot, így normál ablakban fut,
és a Windows-gomb sem tiltott.

Kiadási csomag:

```powershell
pwsh tools/make-release.ps1 -OutDir dist
```

A verzió a közös `debian-kiosk/VERSION`. Egy `vX.Y.Z` tag feltöltésekor a
`.github/workflows/release.yml` a Debian csomag mellé a Windows zip-et
(`KioskClient-windows-X.Y.Z.zip` + `.sha256`) is a Release-hez csatolja.

### Fájlok

```
src/KioskWin/Program.cs        felügyelő (újraindítás) + belépési pont
src/KioskWin/MainForm.cs       böngészőablak, felső sáv, szűrés, PIN-es feloldás
src/KioskWin/Allowlist.cs      allowlist.jq + validate_allowlist megfelelője
src/KioskWin/DomainFilter.cs   domain-szintű allowlist (tinyproxy szabályai)
src/KioskWin/GitHubSync.cs     letöltés a GitHub Contents API-ról
src/KioskWin/SelfUpdate.cs     önfrissítés GitHub Release-ből (update.json)
src/KioskWin/WebContent.cs     kezdőlap, dokumentumlista generálása
src/KioskWin/web/              win.js (híd a helyi oldalak és az app között), blocked.html
src/KioskWin/AdminForm.cs      helyi admin felület
src/KioskWin/AdminWebForm.cs   tartalomszerkesztő (beágyazott admin.html WebView2-ben)
src/KioskWin/AdminBackend.cs   a kiosk-admin-ui.py végpontjainak megfelelője
src/KioskWin/AdminConfig.cs    validate_config / normalize_config
src/KioskWin/AdminGitHub.cs    allowlist letöltése / mentése (Contents API)
src/KioskWin/SiteDiscovery.cs  domain-felderítés
src/KioskWin/DocsInbox.cs      beérkező dokumentumok, Office → PDF
src/KioskWin/UsbDrives.cs      USB-import, biztonságos eltávolítás
src/KioskWin/PinDialog.cs      PIN-kérő számbillentyűzettel
src/KioskWin/KeyboardLock.cs   rendszerbillentyűk tiltása kiosk módban
src/KioskWin/KioskConfig.cs    config.json, DPAPI token, PIN-hash
tests/KioskWin.Tests/          xUnit tesztek
install.ps1, uninstall.ps1     telepítő / eltávolító
tools/make-release.ps1         kiadási zip készítése
tools/test.ps1                 tesztek (Run and Debug)
```
