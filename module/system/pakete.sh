#!/bin/sh
# Paketverwaltung (apt): Warum gehen keine Updates oder Installationen? (nur lesend, ändert nichts)
# Aufruf: pakete.sh [online: ja|nein]   (online = Erreichbarkeit der Paketserver prüfen, Standard ja)
# Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]; die Regeln des Manifests werten diese Marken aus.
# Es werden nur Abhilfen vorgeschlagen, nichts davon wird ausgeführt.
#
# Testhilfen: DIAGNOSTIKER_ETC (statt /etc), DIAGNOSTIKER_VAR (statt /var), DIAGNOSTIKER_PROC (statt /proc);
# Werkzeuge werden über PATH gefunden (in Tests durch Attrappen ersetzbar).
LC_ALL=C
export LC_ALL
ETC=${DIAGNOSTIKER_ETC:-/etc}
VAR=${DIAGNOSTIKER_VAR:-/var}
PROC=${DIAGNOSTIKER_PROC:-/proc}
ONLINE=${1:-ja}
HIER=$(dirname "$0")
TMP=$(mktemp -d 2>/dev/null || echo "/tmp/diag-pakete.$$")
mkdir -p "$TMP"
trap 'rm -rf "$TMP"' EXIT

ok()   { echo "[OK] $*"; }
info() { echo "[INFO] $*"; }
warn() { echo "[WARNUNG] $*"; }
fehl() { echo "[FEHLER] $*"; }

# ---- 1. Gibt es apt? --------------------------------------------------------------------------------------------------
if [ ! -d "$ETC/apt" ] || ! command -v apt-get >/dev/null 2>&1; then
    andere=""
    for w in dnf yum zypper pacman apk; do command -v "$w" >/dev/null 2>&1 && andere="$andere $w"; done
    if [ -n "$andere" ]; then
        info "Dieses System nutzt nicht apt, sondern:$andere. Die Prüfung der Paketverwaltung gibt es bisher nur für apt (Debian, Ubuntu, Linux Mint)."
    else
        info "Auf diesem System gibt es kein apt. Die Prüfung der Paketverwaltung gilt nur für Debian, Ubuntu und Linux Mint."
    fi
    exit 0
fi

# Hinweis für das Live-System: Geprüft wird das laufende System, nicht ein eingebautes Linux auf der Platte.
if [ -r "$ETC/os-release" ]; then
    name=$(grep -m1 '^PRETTY_NAME=' "$ETC/os-release" | sed 's/^PRETTY_NAME=//; s/"//g')
    [ -n "$name" ] && info "Geprüft wird das laufende System: $name."
fi

# ---- 2. Läuft gerade ein Paketvorgang? ---------------------------------------------------------------------------------
laufend=""
for d in "$PROC"/[0-9]*; do
    [ -r "$d/comm" ] || continue
    c=$(cat "$d/comm" 2>/dev/null)
    case "$c" in
        apt|apt-get|aptitude|dpkg|unattended-upgr|synaptic|update-manager|mintUpdate|apt.systemd.dai)
            case " $laufend " in *" $c "*) ;; *) laufend="$laufend $c" ;; esac ;;
    esac
done
if [ -n "$laufend" ]; then
    info "Gerade läuft ein Paketvorgang ($(echo $laufend | tr ' ' ',' | sed 's/,/, /g')). Solange er läuft, ist die Sperre normal: Meldungen wie „Could not get lock“ bedeuten nur „warten“. Erst wenn nichts mehr läuft und die Meldung bleibt, ist etwas hängen geblieben."
fi

# ---- 3. Paketquellen ----------------------------------------------------------------------------------------------------
codenamen=""
if [ -r "$ETC/os-release" ]; then
    for k in VERSION_CODENAME UBUNTU_CODENAME DEBIAN_CODENAME; do
        v=$(grep -m1 "^$k=" "$ETC/os-release" | sed "s/^$k=//; s/\"//g")
        [ -n "$v" ] && codenamen="${codenamen:+$codenamen,}$v"
    done
fi
if command -v python3 >/dev/null 2>&1; then
    python3 -I "$HIER/pakete-quellen.py" "$ETC" "$ONLINE" "$codenamen"
else
    warn "Python 3 fehlt: Die Auswertung der Paketquellen ist auf diesem System nicht möglich."
fi

# ---- 4. apt selbst fragen (ohne Root, ohne Sperre) -----------------------------------------------------------------------
# „apt-get check“ liest Quellen und Paketlisten und prüft die Abhängigkeiten. Fehler in den Quellen erscheinen hier genau so,
# wie sie auch „apt update“ zeigt.
timeout 60 apt-get -o Debug::NoLocking=1 check > "$TMP/check.txt" 2>&1
rc=$?
if [ "$rc" -eq 124 ]; then
    warn "„apt-get check“ hat nach 60 Sekunden nicht geantwortet (sehr langsamer Datenträger oder hängendes Programm)."
else
    fe=$(grep -c '^E: ' "$TMP/check.txt")
    wa=$(grep -c '^W: ' "$TMP/check.txt")
    grep '^E: ' "$TMP/check.txt" | sort -u | head -6 | while IFS= read -r z; do
        fehl "apt meldet: $(echo "$z" | cut -c1-220)"
    done
    grep '^W: ' "$TMP/check.txt" | sort -u | head -4 | while IFS= read -r z; do
        warn "apt warnt: $(echo "$z" | cut -c1-220)"
    done
    if grep -q 'Conflicting values set for option Signed-By' "$TMP/check.txt"; then
        info "Zum Fehler „Conflicting values set for option Signed-By“: Dieselbe Quelle steht zweimal mit verschiedenem Schlüssel in den Quellen (oben steht, in welchen Dateien). Meist hat ein Programm (zum Beispiel ein Cloud-Client) seine Quelle selbst angelegt, obwohl es sie schon gab."
    fi
    if grep -q 'Unmet dependencies\|broken packages' "$TMP/check.txt"; then
        info "Es gibt Pakete mit nicht erfüllten Abhängigkeiten. Vorschlag: „sudo apt --fix-broken install“ (der Diagnostiker führt das nicht aus)."
    fi
    if [ "$rc" -eq 0 ] && [ "$fe" -eq 0 ]; then
        ok "apt liest Quellen und Paketlisten ohne Fehler und findet keine kaputten Abhängigkeiten."
    elif [ "$fe" -eq 0 ]; then
        warn "„apt-get check“ endete mit Fehlercode $rc, ohne eine Fehlermeldung auszugeben."
    fi
fi

# ---- 5. Unterbrochene Vorgänge: dpkg --audit ------------------------------------------------------------------------------
if command -v dpkg >/dev/null 2>&1; then
    timeout 30 dpkg --audit > "$TMP/audit.txt" 2>&1
    if [ -s "$TMP/audit.txt" ]; then
        fehl "dpkg meldet halb installierte oder halb eingerichtete Pakete (ein früherer Vorgang wurde unterbrochen): $(head -3 "$TMP/audit.txt" | tr '\n' ' ' | cut -c1-260)"
        info "Vorschlag (nach Sicherung, der Diagnostiker führt das nicht aus): „sudo dpkg --configure -a“, danach „sudo apt --fix-broken install“."
    else
        ok "dpkg findet keine unterbrochenen Vorgänge (dpkg --audit ist leer)."
    fi
fi

# ---- 6. Gehaltene Pakete ------------------------------------------------------------------------------------------------
if command -v apt-mark >/dev/null 2>&1; then
    h=$(timeout 20 apt-mark showhold 2>/dev/null)
    if [ -n "$h" ]; then
        n=$(echo "$h" | wc -l | tr -d ' ')
        info "$n Paket(e) sind auf „gehalten“ gestellt und bekommen deshalb keine Updates: $(echo "$h" | head -8 | tr '\n' ' ')$( [ "$n" -gt 8 ] && echo '…'). Wer das nicht selbst eingestellt hat: mit „sudo apt-mark unhold <Paket>“ aufheben (Vorschlag)."
    fi
fi

# ---- 7. Alter der Paketlisten -----------------------------------------------------------------------------------------------
stempel="$VAR/lib/apt/periodic/update-success-stamp"
if [ -e "$stempel" ]; then
    jetzt=$(date +%s)
    t=$(stat -c %Y "$stempel" 2>/dev/null)
    if [ -n "$t" ] && [ "$t" -gt 0 ]; then
        tage=$(( (jetzt - t) / 86400 ))
        if [ "$tage" -gt 30 ]; then
            info "Der letzte erfolgreiche „apt update“ liegt $tage Tage zurück. Wenn der Rechner läuft, aktualisiert er sich normalerweise von selbst: Bleibt das aus, ist die automatische Aktualisierung ausgeschaltet oder scheitert (siehe oben)."
        fi
    fi
fi
if [ -d "$VAR/lib/apt/lists" ] && [ -z "$(find "$VAR/lib/apt/lists" -maxdepth 1 -name '*Packages*' 2>/dev/null | head -1)" ] && [ -z "$(find "$VAR/lib/apt/lists" -maxdepth 1 -name '*InRelease' 2>/dev/null | head -1)" ]; then
    warn "Es gibt keine heruntergeladenen Paketlisten (apt update ist noch nie erfolgreich gelaufen, oder sie wurden gelöscht): Installieren und Aktualisieren geht erst nach „sudo apt update“."
fi

# ---- 8. Freier Platz -------------------------------------------------------------------------------------------------------
df -P -k /boot / "$VAR" 2>/dev/null | awk 'NR>1 {print $6, $4}' | sort -u | while read -r punkt frei; do
    [ -n "$frei" ] || continue
    mb=$((frei / 1024))
    case "$punkt" in
        /boot*) grenze=150 ;;
        *) grenze=500 ;;
    esac
    if [ "$mb" -lt "$grenze" ]; then
        warn "Auf $punkt sind nur noch $mb MB frei. Bei so wenig Platz scheitern Updates (auf /boot vor allem neue Kernel). Vorschlag: „sudo apt autoremove“ entfernt nicht mehr gebrauchte Pakete und alte Kernel."
    fi
done
