#!/bin/sh
# SIP-Gegenprobe: Der Diagnostiker tritt selbst als Telefon (baresip) auf und ruft an. Klappt das, liegt der Fehler im Softphone
# des installierten Systems; klappt es nicht, bei Router, Zugangsdaten, Firewall oder Netz.
# Aufruf: sip-gegenprobe.sh <Server: Name oder IPv4> <Dauer in Sekunden> <bereit: ja|nein>
# Zugangsdaten kommen NUR als Umgebungsvariablen (der Diagnostiker übergibt geheime Eingaben so, sie stehen in keinem Protokoll):
#   DIAGNOSTIKER_PARAM_BENUTZER   SIP-Benutzername des IP-Telefons am Router
#   DIAGNOSTIKER_PARAM_KENNWORT   Kennwort des IP-Telefons
#   DIAGNOSTIKER_PARAM_ZIEL       angerufene Nummer
# Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]; die Regeln des Manifests werten diese Marken aus.
#
# Ablauf: baresip (ohne Soundkarte: Testton aus einer erzeugten Datei, G.711) meldet sich an und ruft das Ziel an, gleichzeitig läuft
# derselbe Mitschnitt und dieselbe Auswertung wie beim Testanruf (sip-anruf.sh). Die Zugangsdaten stehen nur in einer Datei im
# nur für Root lesbaren Zwischenordner, der danach gelöscht wird; im Bericht stehen keine Rufnummern und Benutzernamen.
# Der Angerufene hört einen Testton. Notrufnummern und Rufnummern mit Zusatzkosten werden NICHT gewählt.
#
# Testhilfen: DIAGNOSTIKER_SIP_MINDAUER (kleinste Dauer in Sekunden, Standard 30), DIAGNOSTIKER_SIP_MODULPFAD (Ordner der baresip-Module); Werkzeuge über PATH (in Tests Attrappen).
LC_ALL=C
export LC_ALL
SERVER=${1:-fritz.box}
DAUER=${2:-45}
BEREIT=${3:-nein}
BENUTZER=$DIAGNOSTIKER_PARAM_BENUTZER
KENNWORT=$DIAGNOSTIKER_PARAM_KENNWORT
ZIEL=$DIAGNOSTIKER_PARAM_ZIEL
MINDAUER=${DIAGNOSTIKER_SIP_MINDAUER:-30}
HIER=$(dirname "$0")

ok()   { echo "[OK] $*"; }
info() { echo "[INFO] $*"; }
warn() { echo "[WARNUNG] $*"; }
fehl() { echo "[FEHLER] $*"; }

case "$BEREIT" in
    ja|Ja|JA|j|J|yes|y|Y) ;;
    *) info "Die Gegenprobe wurde nicht gestartet (die Antwort war nicht „ja“). Es wurde nichts aufgezeichnet und nichts angerufen."; exit 0 ;;
esac

# ---- Eingaben prüfen (sie landen in einer Konfigurationsdatei und in einer Adresse) ------------------------------------------
case "$SERVER" in
    ""|*[!A-Za-z0-9._:-]*) fehl "Der Servername darf nur aus Buchstaben, Ziffern, Punkt, Doppelpunkt, Minus und Unterstrich bestehen."; exit 0 ;;
esac
case "$BENUTZER" in
    ""|*[!A-Za-z0-9._+-]*) fehl "Der SIP-Benutzername fehlt oder enthält nicht erlaubte Zeichen (erlaubt: Buchstaben, Ziffern, Punkt, Plus, Minus, Unterstrich)."; exit 0 ;;
esac
[ -n "$KENNWORT" ] || { fehl "Das Kennwort des IP-Telefons fehlt."; exit 0; }
CR=$(printf '\r')
case "$KENNWORT" in
    *\"*|*\\*|*"$CR"*|*'
'*) fehl "Das Kennwort darf kein Anführungszeichen, keinen Rückwärtsschrägstrich und keinen Zeilenumbruch enthalten. Am Router ein Kennwort ohne diese Zeichen vergeben."; exit 0 ;;
esac
case "$ZIEL" in
    ""|*[!0-9A-Za-z*#+._-]*) fehl "Die Zielnummer fehlt oder enthält nicht erlaubte Zeichen (erlaubt: Ziffern, *, #, +)."; exit 0 ;;
esac
# Nummern normalisieren, um Notruf und Zusatzkosten zu erkennen (+49 und 0049 werden zu 0)
NORM=$ZIEL
case "$NORM" in +49*) NORM="0${NORM#+49}" ;; 0049*) NORM="0${NORM#0049}" ;; esac
case "$NORM" in
    110|112|911|999|116117|19222|0110|0112)
        fehl "Notrufnummern werden vom Diagnostiker nie gewählt."; exit 0 ;;
    0900*|0137*|0180*|0190*|118[0-9]*|0118*|0700*|032*)
        fehl "Rufnummern mit Zusatzkosten (0900, 0137, 0180, 0190, 118xx, 0700, 032) werden vom Diagnostiker nicht gewählt."; exit 0 ;;
esac
ZIEL_URI=$(printf '%s' "$ZIEL" | sed 's/#/%23/g')
case "$DAUER" in ''|*[!0-9]*) DAUER=45 ;; esac
[ "$DAUER" -lt "$MINDAUER" ] && DAUER=$MINDAUER
[ "$DAUER" -gt 180 ] && DAUER=180

# ---- Voraussetzungen ----------------------------------------------------------------------------------------------------------
if [ "$(id -u 2>/dev/null)" != "0" ]; then
    warn "Die Gegenprobe braucht Administratorrechte (für den Mitschnitt). Den Diagnostiker mit sudo starten (im Live-System läuft er schon mit Rechten)."
    exit 0
fi
for w in baresip tcpdump python3; do
    if ! command -v "$w" >/dev/null 2>&1; then
        case "$w" in
            baresip) warn "Das Programm baresip fehlt (Paket baresip-core). Im Live-System des Sticks ist es enthalten; im installierten System: sudo apt install baresip-core." ;;
            tcpdump) warn "Das Programm tcpdump fehlt (Paket tcpdump)." ;;
            python3) warn "Python 3 fehlt: Die Auswertung ist auf diesem System nicht möglich." ;;
        esac
        exit 0
    fi
done
MODULE=""
for d in $DIAGNOSTIKER_SIP_MODULPFAD /usr/lib/baresip/modules /usr/lib/*/baresip/modules /usr/local/lib/baresip/modules; do
    [ -f "$d/aufile.so" ] && { MODULE=$d; break; }
done
if [ -z "$MODULE" ]; then
    fehl "Die Module von baresip wurden nicht gefunden (Paket baresip-core unvollständig?)."
    exit 0
fi

TMP=$(mktemp -d 2>/dev/null || echo "/tmp/diag-gegenprobe.$$")
mkdir -p "$TMP/bs"
chmod 700 "$TMP"
trap 'rm -rf "$TMP"' EXIT INT TERM

# ---- Konfiguration von baresip (nur dieser Lauf, im Zwischenordner) --------------------------------------------------------------
HALTEN=$((DAUER - 12))
[ "$HALTEN" -lt 10 ] && HALTEN=10
cat > "$TMP/bs/config" <<CONF
module_path		$MODULE
module			account.so
module			menu.so
module			g711.so
module			aufile.so
audio_player		aufile,$TMP/bs/empfangen.wav
audio_source		aufile,$TMP/bs/ton.wav
audio_alert		aufile,$TMP/bs/signal.wav
CONF
# G.711 nur: 8 kHz passt zur Testton-Datei, und jeder Router kann es.
umask 077
printf '<sip:%s@%s>;auth_pass="%s";regint=300\n' "$BENUTZER" "$SERVER" "$KENNWORT" > "$TMP/bs/accounts"
# Testton: 440 Hz, 8 kHz, 16 Bit, mono. Die WAV-Datei wird von Hand geschrieben, weil python3-minimal (Debian) das Modul „wave“ nicht enthält.
python3 -I - "$TMP/bs/ton.wav" "$((HALTEN + 15))" <<'PY'
import math, struct, sys
sek = int(sys.argv[2])
block = b"".join(struct.pack("<h", int(6000 * math.sin(2 * math.pi * 440 * i / 8000))) for i in range(8000))
daten = block * sek
kopf = b"RIFF" + struct.pack("<I", 36 + len(daten)) + b"WAVEfmt " + struct.pack("<IHHIIHH", 16, 1, 1, 8000, 16000, 2, 16) + b"data" + struct.pack("<I", len(daten))
open(sys.argv[1], "wb").write(kopf + daten)
PY

# ---- Mitschnitt und Auswertung wie beim Testanruf, im Hintergrund --------------------------------------------------------------------
DIAGNOSTIKER_SIP_OHNE_AUDIO=1 sh "$HIER/sip-anruf.sh" "$SERVER" "$DAUER" ja > "$TMP/analyse.txt" 2>&1 &
sleep 3

# ---- baresip: anmelden, wählen, halten, auflegen (-t beendet baresip nach der Haltezeit, dabei wird aufgelegt) -------------------------------
# WICHTIG: Bei falschem Kennwort wiederholt baresip die Anmeldung zunächst in schneller Folge (am Prüfstand etwa 16 Versuche in der
# ersten Sekunde, danach nur noch bei laufendem Programm). Deshalb wird baresip beendet, sobald die Anmeldung oder der Anruf mit einem
# Fehlercode scheitert; die ersten Versuche lassen sich damit nicht verhindern. Ob ein Router danach sperrt, ist nicht gemessen.
timeout "$((HALTEN + 10))" baresip -f "$TMP/bs" -e "/dial sip:$ZIEL_URI@$SERVER" -t "$HALTEN" > "$TMP/baresip.log" 2>&1 &
BPID=$!
ABBRUCH=0
while kill -0 "$BPID" 2>/dev/null; do
    sleep 1
    if grep -qE 'reg: [^ ]* \(prio [0-9]*\): [4-6][0-9][0-9] |session closed: [4-6][0-9][0-9]' "$TMP/baresip.log" 2>/dev/null; then
        ABBRUCH=1
        kill "$BPID" 2>/dev/null
        break
    fi
done
wait "$BPID" 2>/dev/null
wait


info "Gegenprobe vom Diagnostiker aus: Er hat sich mit einem eigenen SIP-Client (baresip, G.711, Testton) am Router angemeldet und das Ziel angerufen."
if ! grep -q 'baresip is ready' "$TMP/baresip.log" 2>/dev/null; then
    fehl "baresip konnte nicht starten (Konfiguration oder Module). Die Gegenprobe ist damit nicht aussagekräftig."
elif ! grep -q 'call: connecting' "$TMP/baresip.log" 2>/dev/null; then
    warn "baresip hat den Anruf nicht gewählt. Die Gegenprobe ist damit nicht aussagekräftig."
fi
[ "$ABBRUCH" = "1" ] && info "baresip wurde nach dem ersten Fehlschlag sofort beendet, um weitere Fehlversuche zu vermeiden (einige wenige sind vorher schon beim Router angekommen; bei falschem Kennwort das Kennwort am Router prüfen und nicht mehrfach hintereinander wiederholen)."
cat "$TMP/analyse.txt"

# ---- Urteil im Vergleich ---------------------------------------------------------------------------------------------------------------
if grep -q '^\[FEHLER\]\|^\[WARNUNG\]' "$TMP/analyse.txt" || ! grep -q '^\[OK\] Der Ton fließt in beide Richtungen' "$TMP/analyse.txt"; then
    info "Die Gegenprobe ist nicht fehlerfrei durchgelaufen: Dann liegt der Fehler nicht (nur) im Softphone des installierten Systems, sondern bei Router, Zugangsdaten, Firewall oder Netz. Die Meldungen oben nennen, wo es hakt."
else
    ok "Die Gegenprobe war erfolgreich: Anmeldung, Anruf und Ton in beide Richtungen funktionieren vom Diagnostiker aus. Router, Zugangsdaten und Netz sind in Ordnung; der Fehler liegt in der Software des installierten Systems (Softphone, Audio, Firewall-Einstellungen dieses Rechners). Dort die Prüfungen „Internettelefonie“, „Ton“ und den Testanruf mit Mitschnitt ausführen."
fi
rm -rf "$TMP"
info "Alle Zwischendateien (Konfiguration mit Zugangsdaten, Mitschnitt, Testton) wurden gelöscht."
