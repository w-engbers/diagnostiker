#!/bin/sh
# Ruhezustand (Bereitschaft): Geht der Rechner schlafen, wer hält ihn wach, was weckt ihn? (nur lesend, es wird nicht in den Ruhezustand geschaltet)
# Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]; die Regeln des Manifests werten diese Marken aus.
#
# Testhilfen: DIAGNOSTIKER_SYSFS (statt /sys), DIAGNOSTIKER_PROC (statt /proc), DIAGNOSTIKER_ETC (statt /etc); Werkzeuge über PATH (Attrappen).
LC_ALL=C
export LC_ALL
SYS=${DIAGNOSTIKER_SYSFS:-/sys}
PROC=${DIAGNOSTIKER_PROC:-/proc}
ETC=${DIAGNOSTIKER_ETC:-/etc}

ok()   { echo "[OK] $*"; }
info() { echo "[INFO] $*"; }
warn() { echo "[WARNUNG] $*"; }
fehl() { echo "[FEHLER] $*"; }

# ---- 1. Ist der Ruhezustand überhaupt erlaubt? ----------------------------------------------------------------------------
gesperrt=0
if command -v systemctl >/dev/null 2>&1; then
    for ziel in sleep.target suspend.target; do
        if [ "$(systemctl is-enabled "$ziel" 2>/dev/null)" = "masked" ]; then
            gesperrt=1
            fehl "Der Systemdienst $ziel ist gesperrt („masked“): Der Rechner kann nicht in die Bereitschaft gehen. Wer das nicht gewollt hat: sudo systemctl unmask sleep.target suspend.target hibernate.target hybrid-sleep.target"
        fi
    done
fi
if [ "$gesperrt" = 0 ]; then
    kann=""
    if command -v busctl >/dev/null 2>&1; then
        kann=$(busctl call org.freedesktop.login1 /org/freedesktop/login1 org.freedesktop.login1.Manager CanSuspend 2>/dev/null | sed -n 's/^s "\(.*\)"$/\1/p')
    fi
    case "$kann" in
        yes) ok "Das System meldet: Bereitschaft (Suspend) ist möglich." ;;
        challenge) info "Bereitschaft ist möglich, verlangt aber eine Bestätigung (Anmeldung)." ;;
        no|na) fehl "Das System meldet: Bereitschaft (Suspend) ist nicht möglich (Firmware, Kernel oder Einstellung verbietet sie)." ;;
        *)
            if [ -r "$SYS/power/state" ]; then
                if grep -qw mem "$SYS/power/state"; then ok "Der Kernel bietet Bereitschaft (mem) an."
                else fehl "Der Kernel bietet keine Bereitschaft an (/sys/power/state ohne „mem“)."; fi
            else
                info "Ob die Bereitschaft möglich ist, ließ sich nicht feststellen."
            fi ;;
    esac
fi
if [ -r "$SYS/power/mem_sleep" ]; then
    modus=$(sed -n 's/.*\[\([a-z0-9_]*\)\].*/\1/p' "$SYS/power/mem_sleep")
    alle=$(tr -d '[]' < "$SYS/power/mem_sleep")
    case "$modus" in
        s2idle)
            case " $alle " in
                *" deep "*) info "Schlafmodus: s2idle, obwohl „deep“ möglich wäre: s2idle verbraucht deutlich mehr Strom, und manche Geräte wachen damit leichter auf. Umstellen (nach Absprache): Kernelparameter mem_sleep_default=deep." ;;
                *) info "Schlafmodus: s2idle (Modern Standby, nur das steht zur Verfügung). Der Rechner verbraucht im Schlaf mehr Strom und wacht bei Geräteereignissen leichter auf als mit „deep“." ;;
            esac ;;
        deep) ok "Schlafmodus: deep (S3, klassischer Standby)." ;;
        "") ;;
        *) info "Schlafmodus: $modus." ;;
    esac
fi

# ---- 2. Wer hält den Rechner wach? ----------------------------------------------------------------------------------------
blocker=0
if command -v busctl >/dev/null 2>&1; then
    liste=$(busctl call org.freedesktop.login1 /org/freedesktop/login1 org.freedesktop.login1.Manager ListInhibitors 2>/dev/null)
    if [ -n "$liste" ]; then
        # Die Zeichenketten stehen je Sperre als vier Stück hintereinander: Was, Wer, Warum, Art (block oder delay).
        sperren=$(printf '%s\n' "$liste" | awk -F'"' '{ for (i = 2; i + 6 <= NF; i += 8) printf "%s|%s|%s|%s\n", $(i), $(i+2), $(i+4), $(i+6) }')
        verzoegert=$(printf '%s\n' "$sperren" | grep -c '|delay$')
        printf '%s\n' "$sperren" | grep '|block$' | while IFS='|' read -r was wer warum art; do
            case "$was" in
                *sleep*) echo "[WARNUNG] „$wer“ verhindert den Ruhezustand: $warum" ;;
                *idle*)  echo "[INFO] „$wer“ verhindert das automatische Schlafen bei Untätigkeit ($warum). Der Schlafen-Befehl selbst geht trotzdem." ;;
            esac
        done > "${TMPDIR:-/tmp}/ruhe-blocker.$$"
        cat "${TMPDIR:-/tmp}/ruhe-blocker.$$"
        grep -q . "${TMPDIR:-/tmp}/ruhe-blocker.$$" && blocker=1
        rm -f "${TMPDIR:-/tmp}/ruhe-blocker.$$"
        [ "$verzoegert" -eq 0 ] || info "$verzoegert Programme verzögern den Übergang in den Ruhezustand nur kurz, um sich vorzubereiten (normal)."
    fi
    # Programme, die über die Energieverwaltung der Sitzung (Xfce, MATE) „wach bleiben“ verlangen (Videowiedergabe im Browser u. Ä.).
    pm=$(busctl --user call org.freedesktop.PowerManagement /org/freedesktop/PowerManagement/Inhibit org.freedesktop.PowerManagement.Inhibit GetInhibitors 2>/dev/null)
    if [ -n "$pm" ]; then
        namen=$(printf '%s\n' "$pm" | awk -F'"' 'NF > 1 { for (i = 2; i <= NF; i += 2) printf "%s%s", (n++ ? ", " : ""), $i }')
        if [ -n "$namen" ]; then
            blocker=1
            info "Die Energieverwaltung der Sitzung kennt Programme, die den Rechner wach halten wollen: $namen."
        fi
    fi
fi
[ "$blocker" = 1 ] || ok "Kein Programm verhindert zurzeit den Ruhezustand."

# ---- 3. Was darf den Rechner wecken? --------------------------------------------------------------------------------------
wecker=""
for d in "$SYS"/bus/usb/devices/*; do
    [ -r "$d/power/wakeup" ] || continue
    [ "$(cat "$d/power/wakeup" 2>/dev/null)" = "enabled" ] || continue
    produkt=$(cat "$d/product" 2>/dev/null)
    [ -n "$produkt" ] || continue
    case "$produkt" in *"Host Controller"*) continue ;; esac
    wecker="$wecker${wecker:+, }USB $produkt"
done
for n in "$SYS"/class/net/*; do
    [ -r "$n/device/power/wakeup" ] || continue
    [ "$(cat "$n/device/power/wakeup" 2>/dev/null)" = "enabled" ] || continue
    wecker="$wecker${wecker:+, }Netzwerkkarte $(basename "$n") (Wake-on-LAN)"
done
if [ -n "$wecker" ]; then
    info "Diese Geräte dürfen den Rechner aus der Bereitschaft wecken: $wecker. Wacht der Rechner von selbst auf, ein verdächtiges Gerät zum Test abschalten (Maus und Tastatur sollen meist wecken dürfen)."
else
    info "Kein USB- oder Netzwerkgerät ist als Wecker freigegeben (nur Einschalttaste und eingebaute Geräte)."
fi
if [ -r "$SYS/class/rtc/rtc0/wakealarm" ]; then
    alarm=$(cat "$SYS/class/rtc/rtc0/wakealarm" 2>/dev/null)
    if [ -n "$alarm" ] && [ "$alarm" -gt 0 ] 2>/dev/null; then
        wann=$(date -d "@$alarm" '+%Y-%m-%d %H:%M' 2>/dev/null)
        warn "Ein Weckalarm der Systemuhr ist gesetzt (${wann:-$alarm}): Der Rechner wacht dann von selbst auf (Zeitplan eines Programms oder Dienstes, zum Beispiel Aufnahme, Update oder Wartung)."
    fi
fi

# ---- 4. Einstellungen des Anmeldedienstes (nur, was vom Standard abweicht) -------------------------------------------------------
einst=""
for f in "$ETC/systemd/logind.conf" "$ETC"/systemd/logind.conf.d/*.conf; do
    [ -r "$f" ] || continue
    z=$(grep -E '^(HandleSuspendKey|HandlePowerKey|HandleLidSwitch|HandleLidSwitchExternalPower|IdleAction|IdleActionSec)=' "$f" 2>/dev/null | tr '\n' ' ')
    [ -z "$z" ] || einst="$einst${einst:+; }$(basename "$f"): $z"
done
[ -z "$einst" ] || info "Eingestellt im Anmeldedienst (logind): $einst"

# ---- 5. Verlauf der letzten sieben Tage ---------------------------------------------------------------------------------------
if command -v journalctl >/dev/null 2>&1; then
    journalctl -k --since "-7 days" --no-pager -o short-iso > "${TMPDIR:-/tmp}/ruhe-log.$$" 2>/dev/null
    if grep -qiE 'no journal files|insufficient permissions' "${TMPDIR:-/tmp}/ruhe-log.$$" 2>/dev/null; then
        info "Das Systemprotokoll ist ohne Administratorrechte nicht lesbar: Der Verlauf der Ruhezustände wird nicht ausgewertet (Benutzer in die Gruppe systemd-journal aufnehmen oder als Administrator starten)."
    else
        grep -E 'PM: suspend (entry|exit)' "${TMPDIR:-/tmp}/ruhe-log.$$" | awk '{ print $1, ($0 ~ /suspend entry/ ? "E" : "X") }' > "${TMPDIR:-/tmp}/ruhe-paare.$$"
        eintritte=$(grep -c ' E$' "${TMPDIR:-/tmp}/ruhe-paare.$$")
        kurz=0; start=""; letzte=""; letztedauer=0
        while read -r zeit art; do
            t=$(date -d "$zeit" +%s 2>/dev/null) || continue
            if [ "$art" = "E" ]; then start=$t; startzeit=$zeit
            elif [ -n "$start" ]; then
                dauer=$((t - start))
                [ "$dauer" -ge 120 ] || kurz=$((kurz + 1))
                letzte="$startzeit"; letztedauer=$dauer; start=""
            fi
        done < "${TMPDIR:-/tmp}/ruhe-paare.$$"
        fehler=$(grep -E 'PM: Some devices failed to suspend|failed to suspend|Freezing of tasks failed|PM: suspend of devices aborted|Wakeup pending, aborting suspend|PM: Device .* failed to (suspend|resume)' "${TMPDIR:-/tmp}/ruhe-log.$$" | sed 's/^[^ ]* [^ ]* kernel: //')
        if [ "$eintritte" -eq 0 ]; then
            info "In den letzten 7 Tagen steht kein Ruhezustand im Systemprotokoll (der Rechner war nie in der Bereitschaft, oder das Protokoll reicht nicht so weit zurück)."
        else
            minuten=$((letztedauer / 60))
            ok "In den letzten 7 Tagen $eintritte Mal in die Bereitschaft gegangen. Zuletzt: ${letzte%%+*}, Dauer ${minuten} Minuten."
            if [ "$kurz" -ge 3 ]; then warn "$kurz Mal ist der Rechner nach weniger als 2 Minuten wieder aufgewacht: Ein Gerät oder Programm weckt ihn sofort (siehe Weckquellen oben, besonders Maus, Netzwerkkarte, Weckalarm)."
            elif [ "$kurz" -ge 1 ]; then info "$kurz Mal ist der Rechner nach weniger als 2 Minuten wieder aufgewacht (einzelne Fälle sind normal, zum Beispiel durch eine Mausberührung)."; fi
        fi
        if [ -n "$fehler" ]; then
            n=$(printf '%s\n' "$fehler" | grep -c .)
            warn "Im Systemprotokoll stehen $n Meldungen zu fehlgeschlagenen oder abgebrochenen Ruhezuständen (ein Treiber oder ein Gerät verweigert das Schlafen). Beispiele: $(printf '%s\n' "$fehler" | head -3 | cut -c1-140 | tr '\n' '|')"
        fi
    fi
    rm -f "${TMPDIR:-/tmp}/ruhe-log.$$" "${TMPDIR:-/tmp}/ruhe-paare.$$"
else
    info "journalctl fehlt: Der Verlauf der Ruhezustände wird nicht geprüft."
fi
exit 0
