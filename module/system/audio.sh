#!/bin/sh
# Audio: Ist der Ton an, am richtigen Gerät, und fließen wirklich Daten? (nur lesend, spielt keinen Ton)
# Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]; die Regeln des Manifests werten diese Marken aus.
#
# Je nach System wird der Audioserver PipeWire (wpctl/pw-dump/pw-top), PulseAudio (pactl) oder nur ALSA (amixer) befragt.
# Testhilfen: DIAGNOSTIKER_PROC (statt /proc); Werkzeuge werden über PATH gefunden (in Tests durch Attrappen ersetzbar).
LC_ALL=C
export LC_ALL
PROC=${DIAGNOSTIKER_PROC:-/proc}
HIER=$(dirname "$0")
TMP=$(mktemp -d 2>/dev/null || echo "/tmp/diag-audio.$$")
mkdir -p "$TMP"
trap 'rm -rf "$TMP"' EXIT

ok()   { echo "[OK] $*"; }
info() { echo "[INFO] $*"; }
warn() { echo "[WARNUNG] $*"; }
fehl() { echo "[FEHLER] $*"; }

# ---- 1. PipeWire ----------------------------------------------------------------------------------------------------
if command -v pw-dump >/dev/null 2>&1; then
    if timeout 10 pw-dump > "$TMP/dump.json" 2>/dev/null && [ -s "$TMP/dump.json" ]; then
        info "Audioserver: PipeWire."
        if command -v python3 >/dev/null 2>&1; then
            # Zwei Messungen des Datenflusses, die zweite zählt (die erste zeigt nur den Anfangszustand).
            if command -v pw-top >/dev/null 2>&1; then
                timeout 8 pw-top -b -n 2 > "$TMP/top.txt" 2>/dev/null
            fi
            python3 "$HIER/audio-pipewire.py" "$TMP/dump.json" "$TMP/top.txt"
        else
            warn "Python 3 fehlt: Die Auswertung der Audioströme ist auf diesem System nicht möglich."
        fi
        command -v pactl >/dev/null 2>&1 || info "Das Programm pactl (Paket pulseaudio-utils) ist nicht installiert. Das ist unter PipeWire normal, nur Anleitungen im Netz setzen es oft voraus."
        exit 0
    fi
    warn "PipeWire ist installiert, aber nicht erreichbar (läuft nicht in dieser Sitzung, oder der Dienst ist abgestürzt: systemctl --user status pipewire wireplumber)."
fi

# ---- 2. PulseAudio --------------------------------------------------------------------------------------------------
if command -v pactl >/dev/null 2>&1 && timeout 5 pactl info > "$TMP/pa.txt" 2>/dev/null; then
    info "Audioserver: $(sed -n 's/^Server Name: *//p' "$TMP/pa.txt")."
    senke=$(sed -n 's/^Default Sink: *//p' "$TMP/pa.txt")
    quelle=$(sed -n 's/^Default Source: *//p' "$TMP/pa.txt")
    if [ -z "$senke" ]; then
        fehl "Kein Standard-Ausgabegerät: Es kann kein Ton ausgegeben werden."
    else
        stumm=$(pactl get-sink-mute "$senke" 2>/dev/null | sed 's/.*: *//')
        lauter=$(pactl get-sink-volume "$senke" 2>/dev/null | grep -o '[0-9]*%' | head -1)
        if [ "$stumm" = "yes" ] || [ "$stumm" = "ja" ]; then warn "Standard-Ausgabe $senke: stumm geschaltet."
        elif [ "$lauter" = "0%" ]; then warn "Standard-Ausgabe $senke: Lautstärke steht auf 0."
        else ok "Standard-Ausgabe $senke, Lautstärke ${lauter:-unbekannt}."; fi
    fi
    if [ -n "$quelle" ] && [ "${quelle%.monitor}" = "$quelle" ]; then
        stumm=$(pactl get-source-mute "$quelle" 2>/dev/null | sed 's/.*: *//')
        if [ "$stumm" = "yes" ] || [ "$stumm" = "ja" ]; then warn "Standard-Aufnahme $quelle: stumm geschaltet (Mikrofon aus)."
        else ok "Standard-Aufnahme $quelle."; fi
    fi
    info "Ob in den Audioströmen Daten fließen, lässt sich unter reinem PulseAudio mit diesem Test nicht prüfen."
    exit 0
fi

# ---- 3. Nur ALSA (zum Beispiel im Live-System des Sticks) -------------------------------------------------------------
if [ ! -r "$PROC/asound/cards" ] || ! grep -q '^ *[0-9]' "$PROC/asound/cards" 2>/dev/null; then
    fehl "Keine Soundkarte gefunden: Treiber oder Firmware fehlt, das Gerät ist abgeschaltet (BIOS) oder defekt."
    exit 0
fi
info "Kein Audioserver (PipeWire/PulseAudio) erreichbar: Es werden nur die Soundkarten und ihre Regler (ALSA) geprüft."
grep '^ *[0-9]' "$PROC/asound/cards" | while read -r nr rest; do
    info "Soundkarte $nr: ${rest#*]: }"
done
if command -v amixer >/dev/null 2>&1; then
    grep '^ *[0-9]' "$PROC/asound/cards" | while read -r nr rest; do
        amixer -c "$nr" scontents 2>/dev/null | awk -v karte="$nr" '
            /^Simple mixer control/ { name = $0; sub(/^Simple mixer control .?/, "", name); sub(/.?,[0-9]+$/, "", name); gesehen = 0; next }
            /Playback|Capture/ && /\[(on|off)\]/ {
                if (match($0, /\[[0-9]+%\]/)) pegel = substr($0, RSTART + 1, RLENGTH - 3); else pegel = ""
                aus = ($0 ~ /\[off\]/)
                if (name ~ /^(Master|PCM|Speaker|Headphone|Headset|Front)$/ && $0 ~ /Playback/) {
                    if (aus && (name == "Master" || name == "PCM")) printf "[WARNUNG] Karte %s: Regler %s ist stumm geschaltet.\n", karte, name
                    else if (aus) printf "[INFO] Karte %s: Regler %s ist aus (bei eingestecktem Kopfhörer oder Lautsprecher kann das normal sein).\n", karte, name
                    else if (pegel == "0") printf "[WARNUNG] Karte %s: Regler %s steht auf 0 %%.\n", karte, name
                    else printf "[OK] Karte %s: Regler %s an (%s %%).\n", karte, name, pegel
                }
                if (name ~ /^(Capture|Mic|Internal Mic)$/ && $0 ~ /Capture/ && aus) printf "[WARNUNG] Karte %s: Aufnahme-Regler %s ist stumm geschaltet (Mikrofon aus).\n", karte, name
            }'
    done
else
    info "Das Programm amixer fehlt: Die Regler der Soundkarten werden nicht geprüft."
fi
exit 0
