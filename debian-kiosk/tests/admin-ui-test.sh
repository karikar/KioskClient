#!/usr/bin/env bash
# =============================================================================
# A helyi admin UI (kiosk-admin-ui.py) integrációs tesztje.
# Nem kell root és nem hívja a GitHubot: teszt config/save fájlokkal fut.
# =============================================================================
set -euo pipefail

ROOT="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
TMP="$(mktemp -d)"
cleanup() {
    if [ -n "${SERVER_PID:-}" ]; then
        kill "$SERVER_PID" 2>/dev/null || true
        wait "$SERVER_PID" 2>/dev/null || true
    fi
    rm -rf -- "$TMP"
}
trap cleanup EXIT

if ! command -v python3 >/dev/null 2>&1 || ! command -v curl >/dev/null 2>&1; then
    echo "SKIP: python3 és curl kell a teszthez."
    exit 0
fi

PORT=$((18000 + ($$ % 1000)))
PIN_FILE="$TMP/admin.pin"
CONFIG="$TMP/config.json"
SAVED="$TMP/saved.json"
BYPASS="$TMP/bypass"
mkdir -p "$TMP/docs" "$TMP/inbox"
# Ál-USB: kézi módban a kiosk-usb-import.sh így csatolná (USB_ROOT/<eszköz>)
mkdir -p "$TMP/usb/sdz1/Iratok/2026" "$TMP/usb/sdz1/.rejtett" "$TMP/usb/sdz1/System Volume Information"
printf 'pdf\n' >"$TMP/usb/sdz1/arlista.pdf"
printf 'word\n' >"$TMP/usb/sdz1/Iratok/szabalyzat.docx"
printf 'kep\n' >"$TMP/usb/sdz1/Iratok/2026/plakat.jpg"
printf 'exe\n' >"$TMP/usb/sdz1/program.exe"
printf 'titok\n' >"$TMP/usb/sdz1/.rejtett/titok.pdf"
printf 'sys\n' >"$TMP/usb/sdz1/System Volume Information/x.pdf"
printf 'kivul\n' >"$TMP/kivul.pdf"
ln -s "$TMP/kivul.pdf" "$TMP/usb/sdz1/link.pdf" 2>/dev/null || true
printf '{"id":"sdz1","label":"PENDRIVE","fstype":"vfat","size":8000000000}\n' >"$TMP/usb/.sdz1.json"

SALT="testsalt"
HASH="$(python3 - "$SALT" <<'PY'
import hashlib
import sys
print(hashlib.sha256((sys.argv[1] + "1234").encode()).hexdigest())
PY
)"
printf 'sha256:%s:%s\n' "$SALT" "$HASH" >"$PIN_FILE"

cat >"$CONFIG" <<'JSON'
{
  "start_url": "https://www.szerencsejatek.hu/",
  "sites": [
    { "title": "Szerencsejáték", "url": "https://www.szerencsejatek.hu/" },
    { "title": "TippMix", "url": "https://www.tippmix.hu/" }
  ],
  "extra_domains": ["cdn.example.org"],
  "hidden_urls": [
    "https://hidden.example.org/x",
    { "title": "OTR", "url": "https://v2.otr.hu/" }
  ],
  "refresh_interval_seconds": 300,
  "resolution": "1366x768"
}
JSON

printf '1.2.3\n' >"$TMP/VERSION"
printf 'checked=2026-11-25 10:00:00\ninstalled=1.2.3\nlatest=1.3.0\nresult=available\n' \
    >"$TMP/update-status"

ADMIN_UI_PORT="$PORT" \
ADMIN_PIN_FILE="$PIN_FILE" \
ADMIN_HTML_FILE="$ROOT/web/admin.html" \
UNLOCK_HTML_FILE="$ROOT/web/unlock.html" \
THEME_JS_FILE="$ROOT/web/theme.js" \
KIOSK_THEME_FILE="$TMP/theme" \
KIOSK_VERSION_FILE="$TMP/VERSION" \
KIOSK_UPDATE_STATUS_FILE="$TMP/update-status" \
KIOSK_BYPASS_FILE="$BYPASS" \
ADMIN_BYPASS_MINUTES=15 \
KIOSK_ADMIN_TEST_CONFIG="$CONFIG" \
KIOSK_ADMIN_TEST_SAVE="$SAVED" \
KIOSK_ADMIN_TEST_DISCOVER_FILE="$ROOT/tests/fixtures/discover.html" \
KIOSK_DOCS_DIR="$TMP/docs" \
KIOSK_INBOX_DIR="$TMP/inbox" \
USB_MOUNT_ROOT="$TMP/usb" \
KIOSK_USB_MODE_FILE="$TMP/usb-import-mode" \
KIOSK_CONF="$TMP/nincs.conf" \
KIOSK_ADMIN_TEST_USB_NO_MOUNTCHECK=1 \
KIOSK_ADMIN_TEST_SKIP_DOCS=1 \
KIOSK_ADMIN_TEST_SKIP_POWER=1 \
KIOSK_ADMIN_TEST_SKIP_UPDATE=1 \
KIOSK_ADMIN_TEST_UPDATE_CHECK_RC=10 \
KIOSK_ADMIN_TEST_SKIP_SYNC=1 \
KIOSK_ADMIN_TEST_SKIP_RENDER=1 \
    python3 "$ROOT/bin/kiosk-admin-ui.py" >"$TMP/server.log" 2>&1 &
SERVER_PID=$!

for _ in $(seq 1 50); do
    if curl -s -o /dev/null "http://127.0.0.1:${PORT}/"; then
        break
    fi
    sleep 0.1
done

fail=0
check() {
    if [ "$2" = "$3" ]; then
        printf '  ok   %s\n' "$1"
    else
        printf '  FAIL %s: [%s] != [%s]\n' "$1" "$2" "$3"
        fail=1
    fi
}

post_file() {
    curl -s -o "$TMP/resp.json" -w '%{http_code}' \
        -X POST \
        -H 'Content-Type: application/json' \
        -H 'X-Kiosk-Admin: 1' \
        --data-binary "@$2" \
        "http://127.0.0.1:${PORT}$1"
}

json() {
    python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))[sys.argv[2]])' "$1" "$2"
}

echo "0) Admin oldal kiszolgálása"
code="$(curl -s -o "$TMP/admin.html" -w '%{http_code}' "http://127.0.0.1:${PORT}/")"
check "HTTP 200" "$code" "200"
check "PIN kapu" "$(grep -c 'id="gate"' "$TMP/admin.html")" "1"
check "szerkesztő" "$(grep -c 'id="sites"' "$TMP/admin.html")" "1"
check "power gomb" "$(grep -c 'id="power-btn"' "$TMP/admin.html")" "1"

echo "1) PIN ellenőrzés"
cat >"$TMP/auth-bad.json" <<'JSON'
{"pin":"0000"}
JSON
code="$(post_file /auth "$TMP/auth-bad.json")"
check "rossz PIN 403" "$code" "403"
cat >"$TMP/auth-ok.json" <<'JSON'
{"pin":"1234"}
JSON
code="$(post_file /auth "$TMP/auth-ok.json")"
check "jó PIN 200" "$code" "200"
check "ok válasz" "$(json "$TMP/resp.json" ok)" "True"

echo "2) Konfiguráció betöltése"
code="$(post_file /config "$TMP/auth-ok.json")"
check "HTTP 200" "$code" "200"
check "sites darab" "$(python3 -c 'import json,sys; print(len(json.load(open(sys.argv[1]))["config"]["sites"]))' "$TMP/resp.json")" "2"
check "meta owner" "$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["meta"]["owner"])' "$TMP/resp.json")" "karikar"
check "resolution" "$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["config"]["resolution"])' "$TMP/resp.json")" "1366x768"

echo "3) Mentés (teszt GitHub helyett fájlba)"
cat >"$TMP/save.json" <<'JSON'
{
  "pin": "1234",
  "config": {
    "start_url": "https://uj.example.org/",
    "sites": [
      { "title": "Új oldal", "url": "https://uj.example.org/", "allowed": false }
    ],
    "extra_domains": ["cdn.uj.hu"],
    "hidden_urls": [
      { "title": "Rejtett", "url": "https://rejtett.example.org/" },
      "https://raw.example.org/"
    ],
    "refresh_interval_seconds": 600,
    "resolution": "1920x1080"
  }
}
JSON
code="$(post_file /save "$TMP/save.json")"
check "HTTP 200" "$code" "200"
check "mentett start_url" "$(jq -r '.start_url' "$SAVED")" "https://uj.example.org/"
check "mentett sites" "$(jq -r '.sites | length' "$SAVED")" "1"
check "mentett tiltott oldal" "$(jq -r '.sites[0].allowed' "$SAVED")" "false"
check "mentett extra" "$(jq -r '.extra_domains[0]' "$SAVED")" "cdn.uj.hu"
check "mentett rejtett objektum" "$(jq -r '.hidden_urls[0].title' "$SAVED")" "Rejtett"
check "mentett rejtett string" "$(jq -r '.hidden_urls[1]' "$SAVED")" "https://raw.example.org/"
check "mentett refresh" "$(jq -r '.refresh_interval_seconds' "$SAVED")" "600"
check "mentett resolution" "$(jq -r '.resolution' "$SAVED")" "1920x1080"
check "tv rész nélkül nem kerül tv a fájlba" "$(jq -r 'has("tv")' "$SAVED")" "false"

echo "3b) Visszaolvasás a mentés után"
code="$(post_file /config "$TMP/auth-ok.json")"
check "HTTP 200" "$code" "200"
check "új start_url" "$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["config"]["start_url"])' "$TMP/resp.json")" "https://uj.example.org/"

echo "4) Érvénytelen mentés elutasítva"
cat >"$TMP/save-bad.json" <<'JSON'
{
  "pin": "1234",
  "config": {
    "start_url": "ftp://nope.example.org/",
    "sites": [{ "title": "X", "url": "https://x.example.org/" }],
    "extra_domains": [],
    "hidden_urls": [],
    "refresh_interval_seconds": 300,
    "resolution": ""
  }
}
JSON
code="$(post_file /save "$TMP/save-bad.json")"
check "HTTP 400" "$code" "400"
check "a mentett fájl nem változott" "$(jq -r '.start_url' "$SAVED")" "https://uj.example.org/"

echo "4b) Duplikáció és domain-ütközés"
cat >"$TMP/save-dup.json" <<'JSON'
{
  "pin": "1234",
  "config": {
    "start_url": "https://uj.example.org/",
    "sites": [
      { "title": "A", "url": "https://dup.example.org/" },
      { "title": "B", "url": "https://dup.example.org/" }
    ],
    "extra_domains": [],
    "hidden_urls": [],
    "refresh_interval_seconds": 300,
    "resolution": ""
  }
}
JSON
code="$(post_file /save "$TMP/save-dup.json")"
check "duplikált webcím 400" "$code" "400"

cat >"$TMP/save-conflict.json" <<'JSON'
{
  "pin": "1234",
  "config": {
    "start_url": "https://uj.example.org/",
    "sites": [
      { "title": "Tiltott", "url": "https://blocked.example.org/", "allowed": false }
    ],
    "extra_domains": ["example.org"],
    "hidden_urls": [],
    "refresh_interval_seconds": 300,
    "resolution": ""
  }
}
JSON
code="$(post_file /save "$TMP/save-conflict.json")"
check "domain-ütközés 400" "$code" "400"

echo "4c) Samsung TV - 4 osztás"
cat >"$TMP/save-tv.json" <<'JSON'
{
  "pin": "1234",
  "config": {
    "start_url": "https://uj.example.org/",
    "sites": [
      { "title": "Új oldal", "url": "https://uj.example.org/" },
      { "title": "Tiltott", "url": "https://tiltott.example.net/", "allowed": false }
    ],
    "extra_domains": [],
    "hidden_urls": [{ "title": "OTR", "url": "https://v2.otr.hu/" }],
    "refresh_interval_seconds": 300,
    "resolution": "",
    "tv": { "panels": [
      null,
      { "title": "", "url": "https://v2.otr.hu/" },
      { "title": "Új oldal", "url": "https://uj.example.org" }
    ] }
  }
}
JSON
code="$(post_file /save "$TMP/save-tv.json")"
check "TV mentés 200" "$code" "200"
check "TV: mindig 4 panel" "$(jq -r '.tv.panels | length' "$SAVED")" "4"
check "TV: 1. osztás üres" "$(jq -r '.tv.panels[0]' "$SAVED")" "null"
check "TV: 2. osztás rejtett oldal" "$(jq -r '.tv.panels[1].url' "$SAVED")" "https://v2.otr.hu/"
check "TV: hiányzó cím pótolva" "$(jq -r '.tv.panels[1].title' "$SAVED")" "OTR"
check "TV: 3. osztás" "$(jq -r '.tv.panels[2].title' "$SAVED")" "Új oldal"
check "TV: 4. osztás üres" "$(jq -r '.tv.panels[3]' "$SAVED")" "null"
check "TV: alapból 4 képernyő" "$(jq -r '.tv.screens' "$SAVED")" "4"
check "TV: alapból nincs hang" "$(jq -r '.tv.sound' "$SAVED")" "false"

sed 's#"url": "https://v2.otr.hu/" },#"url": "https://tiltott.example.net/" },#' \
    "$TMP/save-tv.json" >"$TMP/save-tv-blocked.json"
code="$(post_file /save "$TMP/save-tv-blocked.json")"
check "TV: tiltott oldal 400" "$code" "400"

sed 's#"url": "https://v2.otr.hu/" },#"url": "https://idegen.example.com/" },#' \
    "$TMP/save-tv.json" >"$TMP/save-tv-foreign.json"
code="$(post_file /save "$TMP/save-tv-foreign.json")"
check "TV: listán kívüli oldal 400" "$code" "400"

sed 's#"tv": { "panels": \[#"tv": { "panels": [ null, null,#' \
    "$TMP/save-tv.json" >"$TMP/save-tv-five.json"
code="$(post_file /save "$TMP/save-tv-five.json")"
check "TV: 5 panel 400" "$code" "400"
check "TV: hibás mentés nem írt" "$(jq -r '.tv.panels[1].url' "$SAVED")" "https://v2.otr.hu/"

# 2 képernyő + hang: a 3. osztás (látható volt) kiürül; a 2-n túli tiltott oldal nem akadályoz.
sed -e 's#"tv": { "panels": \[#"tv": { "screens": 2, "sound": true, "panels": [#' \
    -e 's#"url": "https://uj.example.org" }#"url": "https://tiltott.example.net/" }#' \
    "$TMP/save-tv.json" >"$TMP/save-tv-two.json"
code="$(post_file /save "$TMP/save-tv-two.json")"
check "TV: 2 képernyő 200" "$code" "200"
check "TV: 2 képernyő mentve" "$(jq -r '.tv.screens' "$SAVED")" "2"
check "TV: hang mentve" "$(jq -r '.tv.sound' "$SAVED")" "true"
check "TV: 2-n túli osztás üres" "$(jq -r '.tv.panels[2]' "$SAVED")" "null"
check "TV: 2. osztás megmaradt" "$(jq -r '.tv.panels[1].url' "$SAVED")" "https://v2.otr.hu/"

sed 's#"tv": { "panels": \[#"tv": { "screens": 5, "panels": [#' \
    "$TMP/save-tv.json" >"$TMP/save-tv-screens.json"
code="$(post_file /save "$TMP/save-tv-screens.json")"
check "TV: 5 képernyő 400" "$code" "400"
sed 's#"tv": { "panels": \[#"tv": { "sound": "igen", "panels": [#' \
    "$TMP/save-tv.json" >"$TMP/save-tv-sound.json"
code="$(post_file /save "$TMP/save-tv-sound.json")"
check "TV: hibás hang érték 400" "$code" "400"

echo "5) Kikapcsolás / újraindítás (teszt módban nem hajtja végre)"
cat >"$TMP/power.json" <<'JSON'
{"pin":"1234","action":"reboot"}
JSON
code="$(post_file /power "$TMP/power.json")"
check "reboot 200" "$code" "200"
cat >"$TMP/power-bad.json" <<'JSON'
{"pin":"1234","action":"format"}
JSON
code="$(post_file /power "$TMP/power-bad.json")"
check "ismeretlen művelet 400" "$code" "400"

echo "5a) Programfrissítés gomb (/update, teszt módban nem indít)"
printf '{"pin":"1234","action":"check"}\n' >"$TMP/upd-check.json"
code="$(post_file /update "$TMP/upd-check.json")"
check "frissítés keresése 200" "$code" "200"
check "új verzió jelezve" "$(json "$TMP/resp.json" available)" "True"
check "telepített verzió a válaszban" "$(json "$TMP/resp.json" version)" "1.2.3"
printf '{"pin":"1234","action":"start"}\n' >"$TMP/upd-start.json"
code="$(post_file /update "$TMP/upd-start.json")"
check "frissítés indítása 200" "$code" "200"
check "frissítés elindult" "$(json "$TMP/resp.json" started)" "True"
printf '{"pin":"9999","action":"start"}\n' >"$TMP/upd-badpin.json"
code="$(post_file /update "$TMP/upd-badpin.json")"
check "frissítés rossz PIN-nel 403" "$code" "403"
printf '{"pin":"1234","action":"rm"}\n' >"$TMP/upd-bad.json"
code="$(post_file /update "$TMP/upd-bad.json")"
check "ismeretlen frissítési művelet elutasítva" "$code" "500"
check "frissítés gombok az admin oldalon" \
    "$(grep -cE 'id="update-(check|start)"' "$ROOT/web/admin.html")" "2"

echo "5u) USB tallózó"
usbq() {
    python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print(eval(sys.argv[2]))' \
        "$TMP/resp.json" "$1"
}
printf '{"pin":"1234"}\n' >"$TMP/usb-list.json"
code="$(post_file /usb/list "$TMP/usb-list.json")"
check "USB lista 200" "$code" "200"
check "alap mód: kézi" "$(usbq 'd["mode"]')" "manual"
check "egy USB eszköz" "$(usbq 'len(d["devices"])')" "1"
check "USB címke" "$(usbq 'd["devices"][0]["label"]')" "PENDRIVE"
check "támogatott fájlok (rejtett/rendszer/exe/link nélkül)" \
    "$(usbq '",".join(f["path"] for f in d["devices"][0]["files"])')" \
    "arlista.pdf,Iratok/szabalyzat.docx,Iratok/2026/plakat.jpg"
printf '{"pin":"9999"}\n' >"$TMP/usb-badpin.json"
code="$(post_file /usb/list "$TMP/usb-badpin.json")"
check "USB lista rossz PIN-nel 403" "$code" "403"

printf '{"pin":"1234","device":"sdz1","files":["arlista.pdf","Iratok/2026/plakat.jpg"]}\n' >"$TMP/usb-imp.json"
code="$(post_file /usb/import "$TMP/usb-imp.json")"
check "kijelöltek bemásolása 200" "$code" "200"
check "2 fájl bemásolva" "$(usbq 'len(d["copied"])')" "2"
check "inboxban: arlista.pdf" "$([ -s "$TMP/inbox/arlista.pdf" ] && echo yes)" "yes"
check "inboxban: plakat.jpg" "$([ -s "$TMP/inbox/plakat.jpg" ] && echo yes)" "yes"
check "nem kijelölt nem került be" "$([ -e "$TMP/inbox/szabalyzat.docx" ] && echo yes || echo no)" "no"
code="$(post_file /usb/import "$TMP/usb-imp.json")"
check "újra bemásolva: névütközés kezelve" "$([ -s "$TMP/inbox/arlista-1.pdf" ] && echo yes)" "yes"

for bad in '../kivul.pdf' 'link.pdf' '/etc/passwd' 'program.exe' '.rejtett/../../kivul.pdf'; do
    printf '{"pin":"1234","device":"sdz1","files":["%s"]}\n' "$bad" >"$TMP/usb-bad.json"
    code="$(post_file /usb/import "$TMP/usb-bad.json")"
    check "tiltott útvonal elutasítva: $bad" "$code" "400"
done
printf '{"pin":"1234","device":"../etc","files":["a.pdf"]}\n' >"$TMP/usb-baddev.json"
code="$(post_file /usb/import "$TMP/usb-baddev.json")"
check "érvénytelen eszköz elutasítva" "$code" "400"
check "nem került be fájl a mappán kívülről" "$([ -e "$TMP/inbox/kivul.pdf" ] && echo yes || echo no)" "no"

printf '{"pin":"1234","mode":"auto"}\n' >"$TMP/usb-mode.json"
code="$(post_file /usb/mode "$TMP/usb-mode.json")"
check "automatikus mód beállítva" "$(usbq 'd["mode"]')" "auto"
check "mód fájl" "$(cat "$TMP/usb-import-mode")" "auto"
printf '{"pin":"1234","mode":"rm -rf"}\n' >"$TMP/usb-mode-bad.json"
code="$(post_file /usb/mode "$TMP/usb-mode-bad.json")"
check "érvénytelen mód elutasítva" "$code" "400"
printf '{"pin":"1234","device":"sdz1"}\n' >"$TMP/usb-eject.json"
code="$(post_file /usb/eject "$TMP/usb-eject.json")"
check "kiadás 200" "$code" "200"
check "USB tallózó az admin oldalon" "$(grep -c 'id="usb-devices"' "$ROOT/web/admin.html")" "1"
# a későbbi inbox-tesztek üres inboxszal indulnak
find "$TMP/inbox" -maxdepth 1 -type f -delete

echo "5b) PIN-es proxy feloldás"
code="$(curl -s -o "$TMP/unlock.html" -w '%{http_code}' "http://127.0.0.1:${PORT}/unlock")"
check "feloldó oldal 200" "$code" "200"
check "PIN mező" "$(grep -c 'id="pin"' "$TMP/unlock.html")" "1"
check "visszazárás gomb" "$(grep -c 'id="lock"' "$TMP/unlock.html")" "1"

cat >"$TMP/unlock-bad.json" <<'JSON'
{"pin":"0000"}
JSON
code="$(post_file /unlock "$TMP/unlock-bad.json")"
check "rossz PIN 403" "$code" "403"

cat >"$TMP/unlock-ok.json" <<'JSON'
{"pin":"1234"}
JSON
code="$(post_file /unlock "$TMP/unlock-ok.json")"
check "feloldás 200" "$code" "200"
check "aktív" "$(json "$TMP/resp.json" active)" "True"
check "bypass fájl létrejött" "$([ -s "$BYPASS" ] && echo yes)" "yes"

curl -s -o "$TMP/status.json" "http://127.0.0.1:${PORT}/unlock-status"
check "státusz aktív" "$(json "$TMP/status.json" active)" "True"

code="$(post_file /lock "$TMP/unlock-ok.json")"
check "visszazárás 200" "$code" "200"
check "bypass fájl törölve" "$([ -e "$BYPASS" ] && echo yes || echo no)" "no"
curl -s -o "$TMP/status2.json" "http://127.0.0.1:${PORT}/unlock-status"
check "státusz inaktív" "$(json "$TMP/status2.json" active)" "False"

echo "5b) Programverzió (/version)"
code="$(curl -s -o "$TMP/version.json" -w '%{http_code}' "http://127.0.0.1:${PORT}/version")"
check "verzió 200" "$code" "200"
check "telepített verzió" "$(json "$TMP/version.json" version)" "1.2.3"
check "legújabb kiadás" "$(json "$TMP/version.json" latest)" "1.3.0"
check "frissítés állapota" "$(json "$TMP/version.json" result)" "available"
check "admin oldal mutatja a verziót" \
    "$(grep -c 'id="version-info"' "$ROOT/web/admin.html")" "1"

echo "5c) Visszazárás PIN nélkül"
printf '{}\n' >"$TMP/lock-empty.json"
code="$(post_file /lock "$TMP/lock-empty.json")"
check "lock PIN nélkül 200" "$code" "200"

echo "5d) Külső domainek keresése"
cat >"$TMP/discover.json" <<'JSON'
{"pin":"1234","url":"https://www.example.org/page"}
JSON
code="$(post_file /discover "$TMP/discover.json")"
check "discover HTTP 200" "$code" "200"
check "saját domain kizárva" \
    "$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print(any(x["domain"] in ("www.example.org","example.org") for x in d["domains"]))' "$TMP/resp.json")" "False"
check "külső domainek" \
    "$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print(len(d["domains"]))' "$TMP/resp.json")" "6"
check "partner link kihagyva" \
    "$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print(any(x["domain"] == "partner.example.com" for x in d["domains"]))' "$TMP/resp.json")" "False"
check "képek domainje" \
    "$(python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); print([x["count"] for x in d["domains"] if x["domain"] == "images.example.net"][0])' "$TMP/resp.json")" "3"

cat >"$TMP/discover-bad.json" <<'JSON'
{"pin":"1234","url":"ftp://nope"}
JSON
code="$(post_file /discover "$TMP/discover-bad.json")"
check "discover érvénytelen 400" "$code" "400"

echo "5e) Helyi dokumentumok"
cat >"$TMP/docs-list.json" <<'JSON'
{"pin":"1234"}
JSON
code="$(post_file /docs/list "$TMP/docs-list.json")"
check "docs lista 200" "$code" "200"
check "docs lista üres" "$(jq -r '.docs | length' "$TMP/resp.json")" "0"

printf 'helló dokumentum\n' >"$TMP/upload.txt"
code="$(curl -s -o "$TMP/upload-resp.json" -w '%{http_code}' \
    -X POST \
    -H 'X-Kiosk-Admin: 1' \
    -H 'X-Kiosk-PIN: 1234' \
    -H 'X-Kiosk-Filename: upload.txt' \
    -H 'Content-Type: application/octet-stream' \
    --data-binary "@$TMP/upload.txt" \
    "http://127.0.0.1:${PORT}/docs/upload")"
check "docs feltöltés 200" "$code" "200"
check "fájl az inboxban" "$([ -f "$TMP/inbox/upload.txt" ] && echo yes || echo no)" "yes"

cat >"$TMP/inbox-list.json" <<'JSON'
{"pin":"1234"}
JSON
code="$(post_file /docs/inbox "$TMP/inbox-list.json")"
check "inbox lista 200" "$code" "200"
check "inbox lista egy elem" "$(jq -r '.inbox | length' "$TMP/resp.json")" "1"

code="$(post_file /docs/process "$TMP/inbox-list.json")"
check "inbox feldolgozás 200" "$code" "200"

cat >"$TMP/inbox-del.json" <<'JSON'
{"pin":"1234","name":"upload.txt"}
JSON
code="$(post_file /docs/inbox/delete "$TMP/inbox-del.json")"
check "inbox törlés 200" "$code" "200"
check "inbox törölve" "$([ -f "$TMP/inbox/upload.txt" ] && echo yes || echo no)" "no"
check "inbox lista üres" "$(jq -r '.inbox | length' "$TMP/resp.json")" "0"

printf '%%PDF-1.4 teszt\n' >"$TMP/docs/test.pdf"
code="$(post_file /docs/list "$TMP/docs-list.json")"
check "docs lista egy elem" "$(jq -r '.docs | length' "$TMP/resp.json")" "1"
cat >"$TMP/docs-del.json" <<'JSON'
{"pin":"1234","name":"test.pdf"}
JSON
code="$(post_file /docs/delete "$TMP/docs-del.json")"
check "docs törlés 200" "$code" "200"
check "docs fájl törölve" "$([ -f "$TMP/docs/test.pdf" ] && echo yes || echo no)" "no"
check "docs lista újra üres" "$(jq -r '.docs | length' "$TMP/resp.json")" "0"

echo "5f) Világos/sötét téma"
code="$(curl -s -o "$TMP/theme.json" -w '%{http_code}' "http://127.0.0.1:${PORT}/theme")"
check "téma GET 200" "$code" "200"
check "alap téma világos" "$(jq -r '.theme' "$TMP/theme.json")" "light"
printf '{"theme":"dark"}\n' >"$TMP/theme-dark.json"
code="$(curl -s -o "$TMP/theme.json" -w '%{http_code}' \
    -X POST -H 'Content-Type: application/json' \
    --data-binary "@$TMP/theme-dark.json" \
    "http://127.0.0.1:${PORT}/theme")"
check "téma POST 200" "$code" "200"
check "téma sötét mentve" "$(jq -r '.theme' "$TMP/theme.json")" "dark"
printf '{"theme":"light"}\n' >"$TMP/theme-light.json"
code="$(curl -s -o /dev/null -w '%{http_code}' \
    -X POST -H 'Content-Type: application/json' \
    --data-binary "@$TMP/theme-light.json" \
    "http://127.0.0.1:${PORT}/theme")"
check "téma vissza világos" "$code" "200"
code="$(curl -s -o /dev/null -w '%{http_code}' "http://127.0.0.1:${PORT}/theme.js")"
check "téma script 200" "$code" "200"

echo "6) Fejléc nélküli kérés elutasítva"
code="$(curl -s -o /dev/null -w '%{http_code}' -X POST \
    -H 'Content-Type: application/json' --data-binary "@$TMP/auth-ok.json" \
    "http://127.0.0.1:${PORT}/config")"
check "HTTP 403" "$code" "403"

echo "7) URL-feldolgozás (--check-url)"
check "nagybetű/útvonal" \
    "$(python3 "$ROOT/bin/kiosk-admin-ui.py" --check-url 'https://WWW.Example.ORG/ut?x=1')" \
    "example.org"
if python3 "$ROOT/bin/kiosk-admin-ui.py" --check-url 'ftp://nope' >/dev/null 2>&1; then
    printf '  FAIL az ftp:// címet el kellett volna utasítani\n'
    fail=1
else
    printf '  ok   ftp:// elutasítva\n'
fi

echo
if [ "$fail" = 0 ]; then
    echo "ADMIN UI TESZT OK"
else
    echo "HIBA az admin UI tesztben"
    exit 1
fi
