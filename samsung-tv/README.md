# KIOSK TV – négyosztásos kijelző Samsung TV-re

Tizen web alkalmazás Samsung Smart TV-re (fejlesztve és méretezve a
**UE32T5302AKXXH** típushoz: 2020-as modell, Tizen 5.5, Full HD). A képernyőt
**4 egyenlő részre** osztja, és mindegyikben egy weboldalt mutat:

```
┌──────────────┬──────────────┐
│ 1 bal felső  │ 2 jobb felső │
├──────────────┼──────────────┤
│ 3 bal alsó   │ 4 jobb alsó  │
└──────────────┴──────────────┘
```

A négy oldalt és a sorrendjüket a **KIOSK admin felületén** választod ki
(„Samsung TV – 4 osztás” kártya), a meglévő **engedélyezett** weboldalak
közül. A választás a GitHubon tárolt `allowlist.json` `tv.panels` mezőjébe
kerül, a TV pedig onnan olvassa.

```
 KIOSK admin ──Mentés──▶ GitHub: allowlist.json ◀──olvasás (N mp-enként)── Samsung TV
```

---

## Az adat formátuma

```json
"tv": {
  "panels": [
    { "title": "TippMix", "url": "https://www.tippmix.hu/" },
    null,
    { "title": "Szerencsejáték", "url": "https://www.szerencsejatek.hu/" },
    null
  ]
}
```

- A tömb sorrendje az osztás: 1. elem = bal felső … 4. elem = jobb alsó.
  `null` = üres osztás.
- Csak engedélyezett oldal választható: a `sites` olyan eleme, amelynél nincs
  `"allowed": false`, vagy egy `hidden_urls` elem. Ezt az admin felület, a
  mentést végző szerver **és** a TV app is ellenőrzi; tiltott oldalt a TV nem
  tölt be („Nem engedélyezett oldal” felirat).
- A TV a `refresh_interval_seconds` értéke szerint (alapból 300 mp, legalább
  30 mp) olvassa újra a fájlt. Csak az az osztás töltődik újra, amelynek a
  címe megváltozott.

---

## GitHub token a TV-hez

Privát repónál a TV-nek olvasási token kell. Készíts **külön** tokent
erre a célra (ne a kiosk írásjogú tokenjét használd):

1. GitHub → Settings → Developer settings → **Fine-grained tokens** → New token
2. Repository access: **Only select repositories** → a kiosk repó
   (alapból `karikar/kiosk`)
3. Permissions → Repository → **Contents: Read-only**
4. A lejáratot érdemes hosszúra állítani, és a lejárat előtt cserélni.

A token a TV saját tárolójában (localStorage) marad, a repóba nem kerül.
Mivel a TV-n tárolódik, csak olvasási jogot adj neki, és csak erre az egy
repóra. Nyilvános repóhoz token nem kell.

---

## Telepítés a TV-re (fejlesztői mód)

Samsung TV-re saját alkalmazás a Samsung áruházon kívül csak **fejlesztői
módban**, Samsung tanúsítvánnyal aláírva telepíthető.

### 1. A TV fejlesztői módja

1. A TV-n: **Kezdőlap → Alkalmazások (Apps)**.
2. A távirányítón üsd be: **1 2 3 4 5** → megjelenik a *Developer mode* ablak.
3. *Developer mode*: **On**, *Host PC IP*: annak a gépnek az IP-címe,
   ahonnan telepítesz.
4. Kapcsold ki-be a TV-t (hálózati kábelből is kihúzható).

A TV IP-címe: Beállítások → Általános → Hálózat → Hálózati állapot.

### 2. Samsung tanúsítvány

A Tizen Studio / VS Code Tizen bővítmény **Certificate Manager**-ében hozz
létre egy **Samsung** típusú, **TV** eszközre szóló tanúsítvány-profilt
(Samsung fiók kell hozzá). A *distributor* tanúsítványba bele kell tenni a TV
**DUID**-ját – ezt a Device Manager mutatja, ha a TV csatlakoztatva van
(`sdb connect <TV-IP>`). Ha már van ilyen profilod egy korábbi TV-apphoz,
az is jó, ha a DUID benne van.

### 3. Csomagolás és telepítés

**VS Code + Tizen bővítmény:** nyisd meg a `samsung-tv` mappát →
parancspaletta → *Tizen: Build Signed Package* (a fenti profillal), majd
*Tizen: Run on TV* / *Install on TV*.

**Tizen CLI (Tizen Studio):**

```bash
sdb connect 192.168.1.50                       # a TV IP-címe
sdb devices                                    # a TV eszközneve, pl. UE32T5302
tizen package -t wgt -s <tanusitvany-profil> -- samsung-tv
tizen install -n "KIOSK TV.wgt" -t <eszkoznev> -- samsung-tv
tizen run -p KioskTvApp.KioskTv -t <eszkoznev>
```

Az app ezután a TV *Alkalmazások* listájában **KIOSK TV** néven jelenik meg.

### 4. Első indítás

Első induláskor (vagy ha a GitHub elutasítja a kérést) a beállító képernyő
nyílik meg:

| Mező | Alapérték |
|---|---|
| Tulajdonos | `karikar` |
| Repó | `kiosk` |
| Ág (branch) | `main` |
| Fájl | `allowlist.json` |
| Token | – (a fenti olvasási token) |

Az alapértékek a [`js/settings.js`](js/settings.js) fájlban vannak; ha
máshol él az allowlist, csomagolás előtt ott is átírhatod őket. A tokent ne
írd bele, ha a `.wgt` fájlt másnak is odaadod.

---

## Távirányító

| Gomb | Funkció |
|---|---|
| **Piros (A)** | beállítások (repó, token) |
| **Zöld (B)** | azonnali frissítés: lista újraolvasása, minden osztás újratöltése |
| **▲ ▼** | a beállításokban mezőváltás |
| **Vissza** | beállításokból kilépés; a fő képernyőn kilépés az appból |

Az app futás közben kikapcsolja a TV képernyővédőjét.

---

## Hálózati hiba esetén

- A TV megjegyzi az utoljára sikeresen letöltött listát, így újraindítás után
  internet nélkül is az utolsó állapotot mutatja.
- Letöltési hibánál a jobb alsó sarokban piros sáv jelzi a hibát, a panelek
  maradnak, és a TV percenként újrapróbálkozik.

---

## Fontos korlát: nem minden oldal ágyazható be

A négy osztás egy-egy beágyazott keretben (`<iframe>`) jelenik meg. Sok
weboldal a szerveréről letiltja, hogy más oldalba ágyazzák
(`X-Frame-Options` vagy CSP `frame-ancestors` fejléc). Ilyenkor az osztás
**üres marad** (szürke, szomorú dokumentum ikon), és ezt az app nem tudja
megkerülni – a TV böngészőmotorja ugyanúgy betartja, mint egy asztali
böngésző.

Asztali Chrome-mal kipróbálva (2026. december):

| Oldal | Beágyazható? |
|---|---|
| tippmix.hu | igen |
| v2.otr.hu | **nem** |
| teletext.hu | **nem** |

A többi oldalt érdemes kipróbálni, mielőtt kiválasztod: nyisd meg az
`index.html`-t egy asztali Chrome-ban (lásd lent) – amit ott nem mutat, a
TV-n sem fogja. Egyéb tudnivalók:

- a sütik (cookie) elfogadására kérő ablakot távirányítóval nem lehet
  bezárni, az az osztásban látszani fog;
- az osztásokba kattintani nem lehet (nincs egér), ez kijelző, nem böngésző;
- egy osztás kb. 960×540 képpont, a weboldal ekkora ablakként jelenik meg
  (a reszponzív oldalak ehhez igazodnak).

---

## Kipróbálás asztali gépen

Az `index.html` Chrome-ban közvetlenül megnyitható (fájlként). **F2** = a
beállítások (piros gomb), **F5**-tel a zöld gomb funkciója. Teljes HD
nézethez a böngészőablak legyen 1920×1080 (F11).

Teszt a panel-logikára:

```bash
node samsung-tv/tests/panels.test.mjs
```

---

## Fájlok

```
config.xml          Tizen alkalmazásleíró (azonosító: KioskTvApp.KioskTv)
index.html          2x2 rács + beállító képernyő
css/style.css       1920x1080 elrendezés
js/settings.js      alapbeállítások (repó, ág, fájl)
js/panels.js        a "tv.panels" értelmezése és ellenőrzése (Node-ban is fut)
js/app.js           GitHub olvasás, frissítés, távirányító
icon.png            alkalmazásikon
tests/              Node teszt
```
