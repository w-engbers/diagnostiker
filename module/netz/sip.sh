#!/bin/sh
# Internettelefonie (SIP) am Router: Grundprüfung ohne Administratorrechte (nur lesend, es wird nicht angerufen).
# Aufruf: sip.sh [Server]   (Name oder IPv4-Adresse des Routers, Standard fritz.box)
# Geprüft: Firewall, Auflösung des Servernamens (IPv4/IPv6), Erreichbarkeit, Weg zum Router (VPN?), weitere Netzschnittstellen,
# Programm auf UDP 5060, laufende Softphones und ihre Audio-Einstellung.
# Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]; die Regeln des Manifests werten diese Marken aus.
# Rufnummern, Benutzernamen und Kennwörter werden nicht abgefragt und nicht ausgegeben.
#
# Testhilfen: DIAGNOSTIKER_PROC (statt /proc), DIAGNOSTIKER_ETC (statt /etc); Werkzeuge über PATH (in Tests Attrappen).
LC_ALL=C
export LC_ALL
PROC=${DIAGNOSTIKER_PROC:-/proc}
ETC=${DIAGNOSTIKER_ETC:-/etc}
SERVER=${1:-fritz.box}
[ -n "$SERVER" ] || SERVER=fritz.box

ok()   { echo "[OK] $*"; }
info() { echo "[INFO] $*"; }
warn() { echo "[WARNUNG] $*"; }
fehl() { echo "[FEHLER] $*"; }

case "$SERVER" in
    *[!A-Za-z0-9._:-]*) fehl "Der Servername „$SERVER“ enthält unzulässige Zeichen (erlaubt: Buchstaben, Ziffern, Punkt, Bindestrich)."; exit 0 ;;
esac

# ---- 1. Servername: IPv4 oder IPv6? ------------------------------------------------------------------------------------
IP4=""
if printf '%s' "$SERVER" | grep -Eq '^[0-9]+\.[0-9]+\.[0-9]+\.[0-9]+$'; then
    IP4=$SERVER
    ok "Als Server ist eine IPv4-Adresse eingetragen ($IP4): Das ist die sicherste Form."
elif command -v getent >/dev/null 2>&1; then
    v4=$(getent ahostsv4 "$SERVER" 2>/dev/null | awk '{print $1}' | sort -u | head -3 | tr '\n' ' ')
    v6=$(getent ahostsv6 "$SERVER" 2>/dev/null | awk '{print $1}' | grep -vi '^::ffff:' | sort -u | head -3 | tr '\n' ' ')
    if [ -n "$v4" ]; then
        IP4=${v4%% *}
        ok "Der Name $SERVER löst auf IPv4 auf: $IP4."
        [ -z "$v6" ] || info "Der Name löst auch auf IPv6 auf ($(printf '%s' "$v6" | wc -w | tr -d ' ') Adresse(n)): Manche Softphones wählen dann IPv6. Bei Verbindungsproblemen die IPv4-Adresse $IP4 als Server eintragen."
    elif [ -n "$v6" ]; then
        warn "Der Name $SERVER löst nur auf IPv6 auf: Ein Softphone, das den Namen als Server verwendet, kann die IPv6-Adresse nehmen und scheitern. Besser die IPv4-Adresse des Routers als Server eintragen (Router: meist 192.168.x.1)."
    else
        fehl "Der Name $SERVER lässt sich nicht auflösen: falscher Name, Router nicht erreichbar oder kein Netz. Stattdessen die IPv4-Adresse des Routers verwenden."
    fi
else
    info "Das Programm getent fehlt: Der Servername wird nicht geprüft."
fi

# ---- 2. Erreichbarkeit und Weg zum Router -------------------------------------------------------------------------------
if [ -n "$IP4" ]; then
    if command -v ping >/dev/null 2>&1; then
        if ping -c 2 -W 2 "$IP4" >/dev/null 2>&1; then ok "Der Server $IP4 antwortet auf Ping."
        else fehl "Der Server $IP4 antwortet nicht auf Ping: Netzwerkkabel/WLAN, falsche Adresse oder der Router beantwortet kein Ping (dann ist das kein Fehler)."; fi
    fi
    if command -v ip >/dev/null 2>&1; then
        weg=$(ip route get "$IP4" 2>/dev/null | head -1)
        dev=$(printf '%s' "$weg" | sed -n 's/.* dev \([^ ]*\).*/\1/p')
        quelle=$(printf '%s' "$weg" | sed -n 's/.* src \([^ ]*\).*/\1/p')
        if [ -z "$dev" ]; then
            fehl "Es gibt keinen Weg zum Server $IP4 (keine Route): Netzwerk nicht verbunden."
        else
            case "$dev" in
                tun*|wg*|tailscale*|zt*|ppp*|vpn*) warn "Der Weg zum Server $IP4 führt über die Schnittstelle $dev (VPN): Sprachdaten laufen dann durch den Tunnel und kommen nicht an. VPN ausschalten oder den Router vom Tunnel ausnehmen." ;;
                *) ok "Eigene Adresse zum Server: ${quelle:-unbekannt} (Schnittstelle $dev)." ;;
            esac
        fi
        # Weitere Schnittstellen mit IPv4, die ein Softphone in den Verbindungsaufbau eintragen könnte.
        extra=$(ip -br addr 2>/dev/null | awk '$2 == "UP" && $3 ~ /^[0-9]+\./ && $1 ~ /^(docker|br-|virbr|veth|lxc|lxd|podman|tailscale|tun|wg|zt)/ {printf "%s ", $1}')
        [ -z "$extra" ] || info "Weitere aktive Netzschnittstellen: ${extra% }. Manche Softphones tragen deren Adresse in den Verbindungsaufbau ein (einseitiger oder fehlender Ton): In den Einstellungen die Netzwerkschnittstelle $dev fest wählen."
    fi
fi

# ---- 3. Firewall -------------------------------------------------------------------------------------------------------
# Wichtig: „systemctl is-active ufw“ meldet „active“, auch wenn ufw ausgeschaltet ist. Maßgeblich ist ENABLED= in ufw.conf.
FW_AN=0
if [ -r "$ETC/ufw/ufw.conf" ]; then
    stand=$(sed -n 's/^ENABLED=//p' "$ETC/ufw/ufw.conf" | head -1 | tr 'A-Z' 'a-z')
    if [ "$stand" = "yes" ]; then
        FW_AN=1
        hilfe=""
        [ -z "$IP4" ] || hilfe=" Abhilfe (nur für den Router): sudo ufw allow from $IP4 to any proto udp"
        warn "Die Firewall (ufw) ist eingeschaltet: Sie kann eingehende Anrufe und Sprachdaten vom Router blockieren.$hilfe"
    else
        ok "Die Firewall (ufw) ist ausgeschaltet (ENABLED=${stand:-?} in ufw.conf). Ein Dienst „ufw: active“ in systemctl besagt nichts: Er läuft auch bei ausgeschalteter Firewall."
    fi
elif command -v ufw >/dev/null 2>&1; then
    info "Die Firewall ufw ist installiert, ihr Zustand ist ohne Administratorrechte nicht lesbar (/etc/ufw/ufw.conf)."
else
    info "Die Firewall ufw ist nicht installiert."
fi
if command -v systemctl >/dev/null 2>&1 && [ "$(systemctl is-active firewalld 2>/dev/null)" = "active" ]; then
    FW_AN=1
    warn "Die Firewall firewalld läuft: Sie kann eingehende Anrufe und Sprachdaten vom Router blockieren (UDP 5060 und die Sprachports freigeben, nur für die Router-Adresse)."
fi
[ "$FW_AN" = 1 ] || info "Weitere Filterregeln (nftables/iptables) lassen sich nur mit Administratorrechten lesen und wurden nicht geprüft."

# ---- 4. Programm auf UDP 5060 -------------------------------------------------------------------------------------------
if command -v ss >/dev/null 2>&1; then
    zeile=$(ss -H -ulpn 2>/dev/null | awk '$4 ~ /:5060$/ {print; exit}')
    if [ -z "$zeile" ]; then
        info "Kein Programm lauscht auf UDP 5060: Entweder läuft kein Softphone, oder es nutzt einen anderen Port (üblich bei zufälliger Portwahl). Für eingehende Anrufe ist der Port der Anmeldung maßgeblich, nicht 5060."
    else
        prog=$(printf '%s' "$zeile" | sed -n 's/.*users:(("\([^"]*\)".*/\1/p')
        if [ -n "$prog" ]; then ok "Das Programm „$prog“ lauscht auf UDP 5060 (SIP)."
        else info "Ein Programm (anderer Benutzer oder Systemdienst) lauscht auf UDP 5060."; fi
    fi
else
    info "Das Programm ss fehlt: Der Port UDP 5060 wird nicht geprüft."
fi

# ---- 5. Laufende Softphones und ihre Audio-Einstellung ---------------------------------------------------------------------
gefunden=0
for d in "$PROC"/[0-9]*; do
    [ -r "$d/comm" ] || continue
    name=$(cat "$d/comm" 2>/dev/null)
    case $(printf '%s' "$name" | tr 'A-Z' 'a-z') in
        zoiper*|linphone*|twinkle*|baresip*|jami*|blink*|ekiga*|sflphone*) ;;
        *) continue ;;
    esac
    # Nur das Hauptprogramm je Name (Kindprozesse gleichen Namens überspringen).
    case " $gesehen " in *" $name "*) continue ;; esac
    gesehen="$gesehen $name"
    gefunden=1
    if [ -r "$d/environ" ] && command -v wpctl >/dev/null 2>&1; then
        if tr '\0' '\n' < "$d/environ" 2>/dev/null | grep -q '^PULSE_LATENCY_MSEC='; then
            ok "Softphone „$name“ läuft und wurde mit PULSE_LATENCY_MSEC gestartet (Puffervorgabe für PipeWire)."
        else
            info "Softphone „$name“ läuft ohne PULSE_LATENCY_MSEC. Unter PipeWire kann das zu einseitigem oder fehlendem Ton führen: Programm mit PULSE_LATENCY_MSEC=30 starten und die Prüfung „Ton“ ausführen, während ein Anruf läuft."
        fi
    else
        info "Softphone „$name“ läuft."
    fi
done
[ "$gefunden" = 1 ] || info "Es läuft kein bekanntes Softphone (Zoiper, Linphone, Twinkle, Baresip, Jami …). Zum Prüfen das Programm starten und die Prüfung wiederholen."

# Autostart-Einträge von Softphones (manche Programme schreiben sie bei jedem Start ohne eigene Umgebungsvariablen neu).
for f in "${HOME:-/nonexistent}"/.config/autostart/*.desktop; do
    [ -r "$f" ] || continue
    grep -qiE '^Exec=.*(zoiper|linphone|twinkle|baresip)' "$f" 2>/dev/null || continue
    if grep -q 'PULSE_LATENCY_MSEC' "$f" 2>/dev/null; then ok "Autostart $(basename "$f"): mit PULSE_LATENCY_MSEC."
    elif command -v wpctl >/dev/null 2>&1; then info "Autostart $(basename "$f"): ohne PULSE_LATENCY_MSEC. Programme überschreiben diesen Eintrag oft bei jedem Start: Die Option „mit dem System starten“ im Programm ausschalten und einen eigenen Autostart-Eintrag mit anderem Namen anlegen."
    fi
done

info "Sperrt der Router nach mehreren falschen Anmeldungen das IP-Telefon (Fritz!Box: Ereignisse), hilft das richtige Kennwort allein nicht sofort: kurz warten oder das IP-Telefon im Router neu einrichten."
info "Diese Prüfung ruft nicht an. Ob beim Telefonieren Sprachdaten in beide Richtungen fließen, zeigt ein Testanruf mit Mitschnitt (Administratorrechte nötig) und die Prüfung „Ton“."
exit 0
