#!/bin/sh
# SIP-Testanruf mit Mitschnitt: Was passiert beim Telefonieren wirklich? (Administratorrechte nötig, nur auf Bestätigung)
# Aufruf: sip-anruf.sh <Server: Name oder IPv4> <Dauer in Sekunden> <bereit: ja|nein>
# Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]; die Regeln des Manifests werten diese Marken aus.
#
# Ablauf: Nach der Bestätigung läuft die Aufnahme (Standard 2 Minuten). In dieser Zeit ruft der Benutzer mit dem Softphone an.
# Aufgenommen wird nur der Verkehr zwischen diesem Rechner und dem Server: SIP (Port 5060/5061) mit Inhalt, der Tonstrom
# nur mit den Kopfdaten der Pakete (die ersten 56 Bytes), also NIE der Ton selbst. Die Aufnahmen liegen in einem
# nur für Root lesbaren Ordner und werden nach der Auswertung gelöscht. Im Bericht stehen nur Zählwerte und Urteile
# (keine Rufnummern, keine Benutzernamen). Es wird nichts verändert.
#
# Testhilfen: DIAGNOSTIKER_SIP_MINDAUER (kleinste erlaubte Dauer in Sekunden, Standard 30); DIAGNOSTIKER_SIP_OHNE_AUDIO (keinen Hinweis zu
# den Audioströmen ausgeben: die Gegenprobe mit eigenem Client hat keine); Werkzeuge über PATH (in Tests Attrappen).
LC_ALL=C
export LC_ALL
SERVER=${1:-fritz.box}
DAUER=${2:-120}
BEREIT=${3:-nein}
MINDAUER=${DIAGNOSTIKER_SIP_MINDAUER:-30}
HIER=$(dirname "$0")

ok()   { echo "[OK] $*"; }
info() { echo "[INFO] $*"; }
warn() { echo "[WARNUNG] $*"; }
fehl() { echo "[FEHLER] $*"; }

case "$BEREIT" in
    ja|Ja|JA|j|J|yes|y|Y) ;;
    *) info "Der Testanruf wurde nicht gestartet (die Antwort war nicht „ja“). Es wurde nichts aufgezeichnet."; exit 0 ;;
esac

case "$SERVER" in
    ""|*[!A-Za-z0-9._:-]*) fehl "Der Servername darf nur aus Buchstaben, Ziffern, Punkt, Doppelpunkt, Minus und Unterstrich bestehen."; exit 0 ;;
esac
case "$DAUER" in ''|*[!0-9]*) DAUER=120 ;; esac
[ "$DAUER" -lt "$MINDAUER" ] && DAUER=$MINDAUER
[ "$DAUER" -gt 600 ] && DAUER=600

if [ "$(id -u 2>/dev/null)" != "0" ]; then
    warn "Der Mitschnitt braucht Administratorrechte. Den Diagnostiker mit sudo starten (im Live-System läuft er schon mit Rechten) und die Prüfung wiederholen."
    exit 0
fi
if ! command -v tcpdump >/dev/null 2>&1; then
    warn "Das Programm tcpdump fehlt (Paket tcpdump): ohne dieses ist kein Mitschnitt möglich."
    exit 0
fi
if ! command -v python3 >/dev/null 2>&1; then
    warn "Python 3 fehlt: Die Auswertung des Mitschnitts ist auf diesem System nicht möglich."
    exit 0
fi

# ---- Server und Schnittstelle -------------------------------------------------------------------------------------
case "$SERVER" in
    [0-9]*.[0-9]*.[0-9]*.[0-9]*) IP=$SERVER ;;
    *) IP=$(getent ahostsv4 "$SERVER" 2>/dev/null | awk 'NR==1 {print $1}') ;;
esac
if [ -z "$IP" ]; then
    fehl "Der Name $SERVER löst nicht auf eine IPv4-Adresse auf. Besser die IPv4-Adresse des Routers eintragen (zum Beispiel 192.168.178.1)."
    exit 0
fi
ROUTE=$(ip route get "$IP" 2>/dev/null | head -1)
IF=$(echo "$ROUTE" | sed -n 's/.* dev \([^ ]*\).*/\1/p')
EIGEN=$(echo "$ROUTE" | sed -n 's/.* src \([^ ]*\).*/\1/p')
if [ -z "$IF" ] || [ -z "$EIGEN" ]; then
    fehl "Es gibt keine Netzwerkverbindung zum Server $SERVER: kein Mitschnitt möglich."
    exit 0
fi

TMP=$(mktemp -d 2>/dev/null || echo "/tmp/diag-sipanruf.$$")
mkdir -p "$TMP"
chmod 700 "$TMP"
trap 'rm -rf "$TMP"' EXIT INT TERM
ip -4 -o addr show 2>/dev/null | awk '{split($4, a, "/"); print a[1], $2}' > "$TMP/adressen.txt"

# ---- Aufnahme -----------------------------------------------------------------------------------------------------------
# -Z root: tcpdump würde sonst nach dem Start auf den Benutzer „tcpdump“ wechseln und könnte nicht in den Ordner schreiben.
# SIP mit Inhalt (Rufnummern stehen darin, deshalb wird er nur ausgewertet, nie angezeigt), der Ton nur mit 56 Bytes je Paket.
timeout "$((DAUER + 5))" tcpdump -i "$IF" -nn -U -Z root -s 1600 -w "$TMP/sip.pcap" "(tcp or udp) and (port 5060 or port 5061)" >/dev/null 2>&1 &
timeout "$((DAUER + 5))" tcpdump -i "$IF" -nn -U -Z root -s 56 -w "$TMP/rtp.pcap" "udp and not port 5060 and not port 5061 and not port 53" >/dev/null 2>&1 &

# Audioströme: pw-top muss in der Sitzung des Benutzers laufen, nicht in der von Root.
BENUTZER=""
[ -n "$SUDO_USER" ] && [ "$SUDO_USER" != "root" ] && BENUTZER=$SUDO_USER
[ -z "$BENUTZER" ] && [ -n "$PKEXEC_UID" ] && BENUTZER=$(id -nu "$PKEXEC_UID" 2>/dev/null)
TOP="-"
if command -v pw-top >/dev/null 2>&1 && command -v runuser >/dev/null 2>&1 && [ -n "$BENUTZER" ] && [ "$BENUTZER" != "root" ]; then
    UID_B=$(id -u "$BENUTZER" 2>/dev/null)
    if [ -n "$UID_B" ]; then
        timeout "$((DAUER + 5))" runuser -u "$BENUTZER" -- env XDG_RUNTIME_DIR="/run/user/$UID_B" LC_ALL=C pw-top -b -n "$DAUER" > "$TMP/pwtop.txt" 2>/dev/null &
        TOP="$TMP/pwtop.txt"
    fi
fi

wait

if [ ! -s "$TMP/sip.pcap" ] && [ ! -s "$TMP/rtp.pcap" ]; then
    fehl "Der Mitschnitt auf der Schnittstelle $IF ist fehlgeschlagen (keine Aufnahmedatei). Läuft tcpdump mit ausreichenden Rechten (Root, AppArmor)?"
    exit 0
fi
tcpdump -nn -tt -A -r "$TMP/sip.pcap" > "$TMP/sip.txt" 2>/dev/null
tcpdump -nn -tt -q -r "$TMP/rtp.pcap" > "$TMP/rtp.txt" 2>/dev/null

info "Aufgenommen wurde auf der Schnittstelle $IF (eigene Adresse $EIGEN) für $DAUER Sekunden, nur der Verkehr mit dem Server."
python3 -I "$HIER/sip-anruf-auswertung.py" "$TMP/sip.txt" "$TMP/rtp.txt" "$TMP/adressen.txt" "$IP" "$EIGEN" "$TOP" "$DAUER"
[ "$TOP" = "-" ] && [ -z "$DIAGNOSTIKER_SIP_OHNE_AUDIO" ] && info "Die Audioströme wurden nicht mitgemessen (PipeWire oder die Benutzersitzung war nicht erreichbar: der Diagnostiker muss mit sudo statt als angemeldeter Root gestartet werden)."

rm -rf "$TMP"
info "Der Mitschnitt wurde gelöscht. Er enthielt Rufnummern und SIP-Benutzernamen, aber keinen Ton."
