# KioskClient

KIOSK rendszer Boltoknak – Xorg nélküli, Debian alapú böngésző-kiosk
(Wayland + cage + Firefox ESR), GitHubról vezérelt allowlisttel és
automatikus programfrissítéssel.

- Dokumentáció, telepítés: [debian-kiosk/README.md](debian-kiosk/README.md)
- Samsung TV négyosztásos kijelző (Tizen web app, pl. UE32T5302AKXXH):
  [samsung-tv/README.md](samsung-tv/README.md) – a 4 oldalt és a sorrendjüket
  a KIOSK admin felületén lehet kiválasztani, a TV a GitHubon lévő
  `allowlist.json`-ból olvassa.
- Windows kliens (WebView2, ugyanazzal a GitHub allowlisttel és kezdőlappal):
  [windows-kiosk/README.md](windows-kiosk/README.md) – a Releases oldalon
  `KioskClient-windows-X.Y.Z.zip`, telepítés: `install.ps1`.
- Telepítés: `sudo bash debian-kiosk/install.sh`
- Új verzió kiadása: `debian-kiosk/VERSION` átírása, majd `git tag vX.Y.Z`
  és `git push origin main vX.Y.Z` – a kioskok óránként figyelik a
  [Releases](../../releases) oldalt, és maguktól frissülnek. Ugyanez a tag a
  Windows-csomagot is elkészíti; a Windows kliensek (1.7.0 utáni verziótól)
  szintén óránként frissülnek maguktól.
