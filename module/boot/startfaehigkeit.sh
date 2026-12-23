#!/bin/sh
# Prüft NUR LESEND, ob die eingebauten Datenträger des Rechners startfähig aussehen (Linux-Live-System, Root nötig).
# Gesucht wird, was typischerweise den Start verhindert: fehlende oder leere EFI-Partition, fehlender Windows-Bootmanager,
# beschädigte Partitionstabelle, Windows ohne Systemdateien, Linux ohne Kernel, fstab mit fehlenden Laufwerken,
# Boot-Menü-Einträge der Firmware ins Leere, Start im falschen Modus (UEFI/BIOS) für das Plattenlayout.
# Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]; die Regeln des Manifests werten diese Marken aus.
#
#
# VORSCHLAGSMODUS: Zu jedem Befund gibt das Skript, wo ein Weg bekannt ist, einen Reparaturvorschlag mit Befehlen aus ("[INFO] Vorschlag …",
# "[INFO]     Befehl: …"). Es führt nichts davon aus, schreibt nichts auf die Datenträger und hängt weiterhin nur lesend ein.
# Zu jedem Datenträger mit Vorschlägen gehört ein Hinweis auf die Sicherung, die vor jeder Reparatur nötig ist.
#
# Testhilfen: DIAGNOSTIKER_EINHAENGEN=<Ordner> verwendet <Ordner>/<Gerätename> statt zu mounten, DIAGNOSTIKER_MODUS=UEFI|BIOS.
LC_ALL=C
export LC_ALL

NF=0     # Zahl der Fehler und Warnungen je Datenträger
ok()   { echo "[OK] $*"; }
info() { echo "[INFO] $*"; }
warn() { echo "[WARNUNG] $*"; NF=$((NF+1)); }
fehl() { echo "[FEHLER] $*"; NF=$((NF+1)); }

# Reparaturvorschläge (nur Text). Zähler über eine Datei, weil manche Prüfungen in Unterprozessen laufen.
vorschlag() { echo "[INFO] Vorschlag (Beta, wird NICHT ausgeführt): $*"; echo x >> "$tmp/vs_alle"; echo x >> "$tmp/vs_platte"; }
vorschlag_fw() { echo "[INFO] Vorschlag (Beta, wird NICHT ausgeführt): $*"; echo x >> "$tmp/vs_alle"; }   # Vorschlag ohne Schreiben auf die Platte (Firmware-Speicher, Windows-Reparaturumgebung, Einstellung): ohne Sicherungshinweis
befehl()    { echo "[INFO]     Befehl: $*"; }
# Nummer einer Partition (aus sysfs; in der Vorschau ein Platzhalter, wenn nicht lesbar)
partnr() { n=$(cat "/sys/class/block/$(basename "$1")/partition" 2>/dev/null); echo "${n:-<Nummer>}"; }
# Befehle, um ein vorhandenes Linux-System von außen zu reparieren: Root-Partition einhängen, chroot, danach die übergebenen Befehle
chroot_befehle() { # Root-Partition, EFI-Partition oder leer, Befehle…
    r=$1; e=$2; shift 2
    befehl "mount $r /mnt"
    [ -n "$e" ] && befehl "mount $e /mnt/boot/efi"
    befehl "for d in dev proc sys; do mount --bind /\$d /mnt/\$d; done"
    for c in "$@"; do befehl "chroot /mnt $c"; done
    befehl "umount -R /mnt"
}

# Wert eines Schlüssels aus einer lsblk-Zeile im Format KEY="value"
val() { printf ' %s\n' "$1" | sed -n "s/.* $2=\"\\([^\"]*\\)\".*/\\1/p" | head -1; }

tmp=$(mktemp -d)
: > "$tmp/vs_alle"; : > "$tmp/vs_platte"
GEHAENGT=0
aushaengen() { [ "$GEHAENGT" = 1 ] && umount "$tmp/m" 2>/dev/null; GEHAENGT=0; }
trap 'aushaengen; rm -rf "$tmp"' EXIT

# einhaengen <Gerät> <Dateisystem>: setzt W auf den Einhängepunkt, nur lesend
einhaengen() {
    W=
    if [ -n "$DIAGNOSTIKER_EINHAENGEN" ]; then
        W="$DIAGNOSTIKER_EINHAENGEN/$(basename "$1")"
        [ -d "$W" ] && return 0
        W=; return 1
    fi
    mp=$(findmnt -rno TARGET -S "$1" 2>/dev/null | head -1)
    if [ -n "$mp" ]; then W=$mp; return 0; fi
    mkdir -p "$tmp/m"
    case "$2" in
        ext2|ext3|ext4) o=ro,noload;            t=$2 ;;
        xfs)            o=ro,norecovery,nouuid; t=xfs ;;
        ntfs)           o=ro;                   t=ntfs-3g ;;
        *)              o=ro;                   t=$2 ;;
    esac
    if mount -t "$t" -o "$o" "$1" "$tmp/m" 2>/dev/null; then GEHAENGT=1; W="$tmp/m"; return 0; fi
    return 1
}

# finde <Ordner> <Name>: Eintrag ohne Beachtung der Groß-/Kleinschreibung (Windows schreibt "Windows", "System32" …)
finde() { find "$1" -maxdepth 1 -iname "$2" 2>/dev/null | head -1; }

if [ "$(id -u)" != 0 ] && [ -z "$DIAGNOSTIKER_EINHAENGEN" ]; then echo KEINE_RECHTE; exit 0; fi

modus=BIOS
[ -d /sys/firmware/efi ] && modus=UEFI
[ -n "$DIAGNOSTIKER_MODUS" ] && modus=$DIAGNOSTIKER_MODUS   # nur für Tests
info "Das Prüfsystem wurde im $modus-Modus gestartet."

# Achtung: lsblk liefert nichts, wenn seine Ausgabe direkt in eine Datei umgeleitet wird (so beobachtet am 13.11.2026), daher über eine Variable.
lsblk_aus=$(lsblk -Pnpo NAME,TYPE,PKNAME,FSTYPE,LABEL,PARTTYPE,PARTFLAGS,PARTUUID,SIZE,MODEL,TRAN,PTTYPE 2>/dev/null)
printf '%s\n' "$lsblk_aus" > "$tmp/alles"
[ -n "$lsblk_aus" ] || { echo "KEINE_DATENTRAEGER"; exit 0; }

# Der Stick selbst wird nicht geprüft.
sticks=$(grep -E 'LABEL="(DIAGBOOT|DIAGDATEN)"' "$tmp/alles" | while read -r z; do val "$z" PKNAME; done | sort -u)

eb=
if [ "$modus" = UEFI ] && command -v efibootmgr >/dev/null 2>&1; then eb=$(efibootmgr -v 2>/dev/null); fi
eintraege=$(printf '%s\n' "$eb" | grep -c '^Boot[0-9A-Fa-f]\{4\}')
alle_partuuid=$(grep 'TYPE="part"' "$tmp/alles" | while read -r z; do val "$z" PARTUUID; done | tr 'A-F' 'a-f')
esp_mit_windows=0
anzahl_platten=0

# ---- Prüfungen je Partition ----------------------------------------------------------------------------------------

pruefe_esp() { # Gerät, Dateisystem, PARTUUID
    p=$1; fs=$2; pu=$(printf '%s' "$3" | tr 'A-F' 'a-f')
    hat_esp=1
    ESP_DEV=$p
    if [ "$fs" != vfat ]; then
        fehl "EFI-Systempartition $p ist nicht FAT-formatiert (gefunden: ${fs:-ohne Dateisystem}) – die Firmware kann sie nicht lesen."
        vorschlag "Die EFI-Partition $p neu mit FAT32 formatieren und den Bootloader neu anlegen (das LÖSCHT ihren Inhalt, vorher sichern). Danach unten die Schritte für den Bootloader."
        befehl "mkfs.fat -F32 $p"
        esp_defekt=1
        return
    fi
    if command -v fsck.fat >/dev/null 2>&1; then
        fsck_aus=$(fsck.fat -n "$p" 2>&1); fsck_rc=$?
        if [ "$fsck_rc" != 0 ]; then
            # Nur das Dirty-Flag oder eine falsche Zusammenfassung freier Cluster sind harmlos (Windows und Linux korrigieren das beim nächsten Schreiben).
            ernst=$(printf '%s\n' "$fsck_aus" | sed 's/^ *//' | grep -Evi '^fsck\.fat|dirty bit|not properly unmounted|free cluster summary|differences between boot sector|mostly harmless|^differences:|^[0-9]+:[0-9a-f]+/[0-9a-f]+$|not automatically fixing|auto-correcting|automatically removing|leaving filesystem unchanged|: [0-9]+ files|perform changes|^$' | head -2 | cut -c1-160)
            if [ -n "$ernst" ]; then
                warn "Das Dateisystem der EFI-Systempartition $p meldet Fehler (fsck.fat): $(printf '%s' "$ernst" | tr '\n' ' ')"
                vorschlag "Das FAT-Dateisystem der EFI-Partition prüfen und automatisch reparieren (nach der Sicherung, die Partition darf nicht eingehängt sein):"
                befehl "fsck.fat -a $p"
            else
                info "Die EFI-Systempartition $p ist als nicht sauber beendet markiert (Dirty-Flag, z. B. nach hartem Ausschalten oder Schnellstart): meist harmlos."
            fi
        fi
    fi
    if ! einhaengen "$p" vfat; then
        fehl "EFI-Systempartition $p lässt sich nicht lesen."
        vorschlag "Zuerst das Dateisystem prüfen (siehe fsck.fat oben); lässt es sich nicht retten, die Partition neu formatieren und den Bootloader neu anlegen."
        befehl "fsck.fat -n $p"
        return
    fi
    if [ ! -d "$W/EFI" ]; then fehl "Die EFI-Systempartition $p ist leer (kein Ordner EFI) – es ist kein Bootloader installiert."; esp_defekt=1; aushaengen; return; fi
    gefunden=0
    if [ -f "$W/EFI/Microsoft/Boot/bootmgfw.efi" ]; then
        gefunden=1; esp_hat_windows=1; ESPW_DEV=$p
        ok "Windows-Bootmanager vorhanden (EFI/Microsoft/Boot/bootmgfw.efi)."
        if [ -f "$W/EFI/Microsoft/Boot/BCD" ]; then
            [ -s "$W/EFI/Microsoft/Boot/BCD" ] || { fehl "Die Boot-Konfiguration (BCD) auf $p ist leer."; esp_defekt=1; }
        else
            fehl "Die Boot-Konfiguration von Windows (EFI/Microsoft/Boot/BCD) fehlt auf $p – Windows startet nicht (Reparatur: bcdboot)."
            esp_defekt=1
        fi
    fi
    for ordner in "$W"/EFI/*/; do
        n=$(basename "$ordner")
        case "$n" in Microsoft|BOOT|'*') continue ;; esac
        if ls "$ordner"*.efi "$ordner"*.EFI >/dev/null 2>&1; then gefunden=1; info "Bootloader-Ordner EFI/$n (z. B. Linux) vorhanden."; fi
    done
    if [ -f "$W/EFI/BOOT/BOOTX64.EFI" ] || [ -f "$W/EFI/Boot/bootx64.efi" ]; then
        gefunden=1; info "Fallback-Bootdatei EFI/BOOT/BOOTX64.EFI vorhanden (startet auch ohne Boot-Menü-Eintrag)."
        esp_hat_fallback=1
    fi
    [ "$gefunden" = 1 ] || { fehl "Auf der EFI-Systempartition $p liegt kein Bootloader (weder Windows noch Linux noch Fallback)."; esp_defekt=1; }
    [ "$esp_hat_windows" = 1 ] && esp_mit_windows=1
    # Passt jeder Boot-Menü-Eintrag dieser Partition zu einer vorhandenen Datei?
    if [ -n "$eb" ] && [ -n "$pu" ]; then
        : > "$tmp/eintrag_nr"
        printf '%s\n' "$eb" | grep -i "$pu" | while read -r e; do
            name=$(printf '%s' "$e" | sed 's/^Boot[0-9A-Fa-f]*\*\{0,1\} *//; s/[[:space:]]*HD(.*//')
            pfad=$(printf '%s' "$e" | sed -n 's/.*[Ff]ile(\([^)]*\)).*/\1/p' | tr '\\' '/')
            [ -n "$pfad" ] || pfad=$(printf '%s' "$e" | sed -n 's/.*)\/\(\\[^ )]*\).*/\1/p' | tr '\\' '/')   # ältere Schreibweise ohne File()
            [ -n "$pfad" ] || continue
            nr=$(printf '%s' "$e" | sed -n 's/^Boot\([0-9A-Fa-f]\{4\}\).*/\1/p')
            if [ ! -f "$W$pfad" ]; then
                echo "[FEHLER] Der Boot-Menü-Eintrag „$name“ verweist auf $pfad, diese Datei fehlt auf $p – der Eintrag kann nicht starten."
                echo "$nr" >> "$tmp/eintrag_nr"
            fi
        done > "$tmp/eintrag"
        if [ -s "$tmp/eintrag" ]; then
            cat "$tmp/eintrag"; NF=$((NF+$(grep -c . "$tmp/eintrag")))
            vorschlag_fw "Den toten Boot-Menü-Eintrag aus der Firmware entfernen (ändert nur den Firmware-Speicher, nicht die Platte); die fehlende Datei stellt der Bootloader-Vorschlag unten wieder her:"
            while read -r nr; do [ -n "$nr" ] && befehl "efibootmgr -b $nr -B"; done < "$tmp/eintrag_nr"
        fi
    fi
    aushaengen
}

pruefe_ntfs() { # Gerät
    p=$1
    if command -v ntfsinfo >/dev/null 2>&1 && ntfsinfo -m "$p" 2>/dev/null | grep -qi 'dirty'; then
        warn "Das NTFS-Dateisystem auf $p ist als „nicht sauber beendet“ markiert (Absturz, Stromausfall oder Schnellstart) – Windows prüft es beim nächsten Start (chkdsk)."
        vorschlag_fw "Windows einmal normal starten lassen (es prüft selbst) oder in der Reparaturumgebung „chkdsk /f“ auf dem Systemlaufwerk ausführen. Von Linux aus nur im Notfall: ntfsfix löscht lediglich die Markierung und repariert nichts."
    fi
    if ! einhaengen "$p" ntfs; then
        warn "Die NTFS-Partition $p lässt sich nicht einhängen (stark beschädigt, im Ruhezustand oder gesperrt)."
        vorschlag_fw "Windows vollständig herunterfahren lassen (Schnellstart und Ruhezustand halten das Dateisystem gesperrt) und es dann in der Windows-Reparaturumgebung mit „chkdsk /f“ prüfen. Von Linux aus nichts erzwingen (kein „force“ beim Einhängen)."
        return
    fi
    wdir=$(finde "$W" windows)
    if [ -z "$wdir" ]; then aushaengen; return; fi
    s32=$(finde "$wdir" system32)
    if [ -z "$s32" ]; then fehl "Auf $p gibt es einen Ordner Windows, aber ohne System32 – die Windows-Installation ist unvollständig."; aushaengen; return; fi
    hat_win=1
    info "Windows-Installation auf $p gefunden."
    kern=$(finde "$s32" ntoskrnl.exe)
    sysdef=0
    if [ -z "$kern" ]; then fehl "Auf $p fehlt der Windows-Kernel (System32/ntoskrnl.exe) – Windows kann nicht starten."; sysdef=1
    elif [ ! -s "$kern" ]; then fehl "Der Windows-Kernel auf $p ist leer oder beschädigt."; sysdef=1; fi
    if [ "$pttype" = gpt ]; then lader=winload.efi; else lader=winload.exe; fi
    wl=$(finde "$s32" "$lader")
    if [ -z "$wl" ]; then fehl "Auf $p fehlt der Windows-Ladevorgang (System32/$lader) – Windows startet nicht."; sysdef=1
    elif [ ! -s "$wl" ]; then fehl "System32/$lader auf $p ist leer oder beschädigt."; sysdef=1; fi
    cfg=$(finde "$s32" config)
    if [ -z "$cfg" ] || [ -z "$(finde "$cfg" SYSTEM)" ]; then fehl "Auf $p fehlt die Registrierungsdatei config/SYSTEM – Windows startet nicht (Wiederherstellung nötig)."; sysdef=1
    elif [ ! -s "$(finde "$cfg" SYSTEM)" ]; then fehl "Die Registrierungsdatei config/SYSTEM auf $p ist leer."; sysdef=1; fi
    if [ "$sysdef" = 1 ]; then
        vorschlag_fw "Fehlende Windows-Systemdateien lassen sich nur von Windows selbst ersetzen: mit einem Windows-Installationsmedium in die Reparaturumgebung starten (Computerreparaturoptionen, Eingabeaufforderung) und der Reihe nach versuchen: Starthilfe, dann"
        befehl "sfc /scannow /offbootdir=C:\\ /offwindir=C:\\Windows"
        befehl "DISM /Image:C:\\ /Cleanup-Image /RestoreHealth"
        vorschlag_fw "Fehlt nur config\\SYSTEM, kann ein Registrierungsabbild aus config\\RegBack passen (falls vorhanden; erst die vorhandene Datei umbenennen, nicht überschreiben). Die Laufwerksbuchstaben in der Reparaturumgebung weichen oft ab (mit „dir“ prüfen)."
    fi
    [ -n "$(finde "$W" hiberfil.sys)" ] && info "Auf $p liegt hiberfil.sys (Ruhezustand oder Schnellstart): Dateien nicht von außen verändern, Windows könnte sonst beschädigt werden."
    [ -n "$(finde "$W" bootmgr)" ] && { hat_bootmgr=1; BOOTMGR_DEV=$p; }
    aushaengen
}

pruefe_linux() { # Gerät, Dateisystem
    p=$1; fs=$2
    if ! einhaengen "$p" "$fs"; then warn "Die Partition $p ($fs) lässt sich nicht einhängen."; return; fi
    root=0; [ -d "$W/etc" ] && { [ -r "$W/etc/os-release" ] || [ -r "$W/usr/lib/os-release" ]; } && root=1
    bootdir=$W; [ -d "$W/boot" ] && bootdir="$W/boot"
    kernel=$(ls "$bootdir"/vmlinuz* "$bootdir"/vmlinux* "$bootdir"/Image* 2>/dev/null | head -1)
    if [ "$root" = 0 ]; then
        if [ -n "$kernel" ]; then hat_linuxboot=1; info "Boot-Partition mit Linux-Kernel auf $p gefunden."; fi
        aushaengen; return
    fi
    hat_linux=1
    LROOT=$p
    LEFI=; [ "$modus" = UEFI ] && [ "$pttype" = gpt ] && LEFI=$ESP_DEV
    name=$(cat "$W/etc/os-release" "$W/usr/lib/os-release" 2>/dev/null | sed -n 's/^PRETTY_NAME=//p' | head -1 | tr -d '"')
    info "Linux-Installation auf $p gefunden (${name:-unbekannt})."
    sep_boot=0
    if [ -r "$W/etc/fstab" ]; then
        grep -v '^[[:space:]]*#' "$W/etc/fstab" | awk '$2=="/boot"{f=1} END{exit !f}' && sep_boot=1
    fi
    if [ -z "$kernel" ]; then
        if [ "$sep_boot" = 1 ]; then info "Der Kernel liegt auf einer eigenen /boot-Partition."
        else
            fehl "Auf $p (Linux) ist kein Kernel vorhanden (/boot/vmlinuz*) – das System kann nicht starten."
            vorschlag "Den Kernel im vorhandenen System neu installieren (nötig: Netzwerk; Paketname Ubuntu linux-image-generic, Debian linux-image-amd64; eine eigene /boot-Partition vorher einhängen):"
            chroot_befehle "$p" "$LEFI" "apt install --reinstall linux-image-generic" "update-grub"
        fi
    else
        if [ -z "$(ls "$bootdir"/initrd* "$bootdir"/initramfs* 2>/dev/null)" ]; then
            warn "Auf $p gibt es einen Kernel, aber kein initrd/initramfs – die meisten Systeme starten so nicht."
            vorschlag "Das initramfs im vorhandenen System neu erzeugen:"
            chroot_befehle "$p" "$LEFI" "update-initramfs -c -k all" "update-grub"
        fi
    fi
    # fstab: verweist sie auf Laufwerke, die es nicht mehr gibt?
    if [ -r "$W/etc/fstab" ]; then
        grep -v '^[[:space:]]*#' "$W/etc/fstab" | awk 'NF>=4 {print $1 "\t" $2 "\t" $4}' > "$tmp/fstab"
        while IFS="$(printf '\t')" read -r spec mp opts; do
            case "$opts" in *nofail*|*noauto*) continue ;; esac
            case "$spec" in
                UUID=*)      v=${spec#UUID=};      b=$(blkid -U "$v" 2>/dev/null) ;;
                LABEL=*)     v=${spec#LABEL=};     b=$(blkid -L "$v" 2>/dev/null) ;;
                PARTUUID=*)  v=${spec#PARTUUID=};  b=$(blkid -t "PARTUUID=$v" -o device 2>/dev/null) ;;
                *) continue ;;
            esac
            [ -n "$b" ] && continue
            case "$mp" in
                /|/boot|/boot/efi|/usr|/var) fehl "fstab auf $p: $spec für $mp existiert nicht – der Start bleibt hängen oder landet in der Notfall-Shell (Platte getauscht oder Partition neu angelegt?)." ;;
                *) warn "fstab auf $p: $spec für $mp existiert nicht – der Start verzögert sich oder bleibt hängen (mit „nofail“ ginge er weiter)." ;;
            esac
            vorschlag "In der fstab des Systems auf $p den Eintrag für $mp berichtigen (die Datei sichern, dann die Kennung durch die jetzige ersetzen; „blkid“ zeigt UUID und Bezeichnung der vorhandenen Partitionen, ein nicht mehr benötigtes Laufwerk besser auskommentieren oder mit „nofail“ versehen):"
            befehl "blkid"
            befehl "mount $p /mnt && cp /mnt/etc/fstab /mnt/etc/fstab.vor-reparatur && nano /mnt/etc/fstab"
        done < "$tmp/fstab"
    fi
    if [ "$fs" = ext2 ] || [ "$fs" = ext3 ] || [ "$fs" = ext4 ]; then
        if command -v dumpe2fs >/dev/null 2>&1; then
            zustand=$(dumpe2fs -h "$p" 2>/dev/null | sed -n 's/^Filesystem state: *//p')
            if [ -n "$zustand" ] && [ "$zustand" != clean ]; then
                warn "Das Dateisystem auf $p ist nicht sauber (Zustand: $zustand) – beim Start läuft eine Prüfung oder es wird nur lesend eingehängt."
                vorschlag "Das Dateisystem prüfen und reparieren (nach der Sicherung, die Partition darf nicht eingehängt sein; bei Fehlern „e2fsck“ zuerst mit -n probieren, es ändert dann nichts):"
                befehl "e2fsck -f -n $p"
                befehl "e2fsck -f -p $p"
            fi
        fi
    fi
    if [ -z "$(ls "$bootdir"/grub/grub.cfg "$bootdir"/grub2/grub.cfg "$bootdir"/loader/loader.conf "$bootdir"/extlinux/extlinux.conf 2>/dev/null)" ] && [ "$sep_boot" = 0 ]; then
        warn "Auf $p fehlt eine Bootloader-Konfiguration (grub.cfg, loader.conf, extlinux.conf)."
        vorschlag "Die GRUB-Konfiguration im vorhandenen System neu erzeugen:"
        chroot_befehle "$p" "$LEFI" "update-grub"
    fi
    aushaengen
}

# ---- Je Datenträger ------------------------------------------------------------------------------------------------

grep 'TYPE="disk"' "$tmp/alles" > "$tmp/platten"
while read -r pz; do
    d=$(val "$pz" NAME)
    skip=0; for s in $sticks; do [ "$s" = "$d" ] && skip=1; done
    [ "$skip" = 1 ] && continue
    anzahl_platten=$((anzahl_platten+1))
    NF=0
    pttype=$(val "$pz" PTTYPE)
    tran=$(val "$pz" TRAN)
    echo
    info "Datenträger $d: $(val "$pz" MODEL), $(val "$pz" SIZE), Anschluss ${tran:-unbekannt}, Partitionstabelle ${pttype:-keine}."

    ESP_DEV=; ESPW_DEV=; esp_defekt=0; LROOT=; LEFI=; verschl=; BOOTMGR_DEV=; : > "$tmp/vs_platte"
    hat_esp=0; hat_win=0; hat_linux=0; hat_linuxboot=0; hat_bootmgr=0; hat_biosgrub=0; aktiv=0; esp_hat_windows=0; esp_hat_fallback=0

    # Partitionstabelle selbst
    case "$pttype" in
        gpt) if command -v sgdisk >/dev/null 2>&1; then
                 v=$(sgdisk -v "$d" 2>&1)
                 # „No problems found“ steht auch dann am Ende, wenn eine der beiden Kopien (Haupt- oder Sicherungskopie) kaputt ist und sgdisk sie aus der anderen ersetzt hat.
                 hk=$(printf '%s\n' "$v" | sed -n 's/^Main header: *//p'); sk=$(printf '%s\n' "$v" | sed -n 's/^Backup header: *//p')
                 ht=$(printf '%s\n' "$v" | sed -n 's/^Main partition table: *//p'); st=$(printf '%s\n' "$v" | sed -n 's/^Backup partition table: *//p')
                 if printf '%s' "$v" | grep -q 'Creating new GPT entries'; then
                     warn "Auf $d gibt es keine gültige GPT (weder Haupt- noch Sicherungskopie lesbar), nur noch eine Schutz-MBR."
                     vorschlag "Eine ganz zerstörte GPT lässt sich nicht automatisch heilen. Mit TestDisk die Partitionen suchen lassen (nach der Sicherung der ersten MiB und, wenn möglich, einem Abbild der Platte); nichts schreiben, bevor die gefundene Aufteilung stimmt:"
                     befehl "testdisk $d"
                 elif [ "$hk" = ERROR ] || [ "$sk" = ERROR ] || [ "$ht" = ERROR ] || [ "$st" = ERROR ]; then
                     teile=
                     [ "$hk" = ERROR ] && teile="$teile Haupt-Kopfdaten"; [ "$sk" = ERROR ] && teile="$teile Sicherungs-Kopfdaten"
                     [ "$ht" = ERROR ] && teile="$teile Haupt-Partitionstabelle"; [ "$st" = ERROR ] && teile="$teile Sicherungs-Partitionstabelle"
                     if { [ "$hk" = OK ] || [ "$sk" = OK ]; } && { [ "$ht" = OK ] || [ "$st" = OK ]; }; then
                         warn "Die GPT auf $d ist beschädigt (fehlerhaft:$(printf '%s' "$teile" | sed 's/ /, /g; s/^,//')); die jeweils andere Kopie ist in Ordnung."
                         vorschlag "Die GPT aus der heilen Kopie wiederherstellen (schreibt auf $d, vorher die Sicherung unten anlegen; sgdisk ersetzt dabei die beschädigte Kopie durch die heile):"
                         befehl "sgdisk -e $d"
                     else
                         warn "Die GPT auf $d ist beschädigt (fehlerhaft:$(printf '%s' "$teile" | sed 's/ /, /g; s/^,//')) und keine vollständige Kopie ist in Ordnung."
                         vorschlag "Hier hilft keine Sicherungskopie der Tabelle: mit TestDisk die Partitionen suchen lassen (nach der Sicherung der ersten MiB):"
                         befehl "testdisk $d"
                     fi
                 elif ! printf '%s' "$v" | grep -q 'No problems found'; then
                     warn "Die GPT-Partitionstabelle auf $d meldet Probleme: $(printf '%s' "$v" | grep -i 'problem\|error\|warning\|mismatch' | head -1 | cut -c1-150)"
                     if printf '%s' "$v" | grep -q "doesn't reside"; then
                         vorschlag "Die Sicherungskopie der GPT liegt nicht am Plattenende (die Platte ist größer als beim Anlegen, zum Beispiel nach dem Klonen); sie lässt sich ans Ende verschieben (schreibt auf $d, vorher die Sicherung unten anlegen):"
                         befehl "sgdisk -e $d"
                     fi
                 fi
             fi ;;
        dos) if command -v sfdisk >/dev/null 2>&1; then
                 v=$(sfdisk -V "$d" 2>&1)
                 if ! printf '%s' "$v" | grep -qi 'No errors found'; then
                     warn "Die MBR-Partitionstabelle auf $d meldet Probleme: $(printf '%s' "$v" | head -1 | cut -c1-150)"
                     vorschlag "Eine beschädigte MBR-Tabelle nicht von Hand ändern: Mit TestDisk die Partitionen suchen lassen (nach der Sicherung der ersten MiB):"
                     befehl "testdisk $d"
                 fi
             fi ;;
        "") info "Auf $d gibt es keine Partitionstabelle (leer oder das ganze Gerät ist ein Dateisystem)." ;;
    esac

    grep "PKNAME=\"$d\"" "$tmp/alles" | grep 'TYPE="part"' > "$tmp/teile"
    [ -s "$tmp/teile" ] || info "Auf $d gibt es keine Partitionen."
    while read -r z; do
        p=$(val "$z" NAME); fs=$(val "$z" FSTYPE); pt=$(val "$z" PARTTYPE | tr 'A-F' 'a-f'); fl=$(val "$z" PARTFLAGS); pu=$(val "$z" PARTUUID)
        case "$fl" in *0x80*|*0X80*) aktiv=1 ;; esac
        case "$pt" in
            c12a7328-f81f-11d2-ba4b-00a0c93ec93b|0xef) pruefe_esp "$p" "$fs" "$pu"; continue ;;
            21686148-6449-6e6f-744e-656564454649)      hat_biosgrub=1; continue ;;
        esac
        case "$fs" in
            BitLocker)   verschl="$verschl bitlocker"; info "Partition $p ist mit BitLocker verschlüsselt: der Inhalt lässt sich von außen nicht prüfen. Nach Änderungen an Firmware oder Boot-Dateien fragt Windows den Wiederherstellungsschlüssel ab." ;;
            crypto_LUKS) verschl="$verschl luks:$p"; info "Partition $p ist mit LUKS verschlüsselt: der Inhalt lässt sich ohne Kennwort nicht prüfen." ;;
            LVM2_member) info "Partition $p gehört zu LVM: die logischen Laufwerke werden hier nicht geprüft." ;;
            ntfs)        pruefe_ntfs "$p" ;;
            ext2|ext3|ext4|xfs|btrfs|f2fs) pruefe_linux "$p" "$fs" ;;
        esac
    done < "$tmp/teile"

    # Bootloader auf der EFI-Partition fehlt oder ist kaputt: Vorschlag je nachdem, was auf dieser Platte liegt
    if [ "$esp_defekt" = 1 ] && [ -n "$ESP_DEV" ]; then
        if [ "$hat_win" = 1 ]; then
            vorschlag "Die Windows-Startdateien auf der EFI-Partition neu schreiben. In der Windows-Reparaturumgebung (Installationsmedium, Eingabeaufforderung): die EFI-Partition mit diskpart einen Buchstaben geben (S:) und den Systembuchstaben von Windows mit „dir“ ermitteln (hier C:):"
            befehl "diskpart  →  list vol  →  select vol <Nummer der EFI-Partition>  →  assign letter=S  →  exit"
            befehl "bcdboot C:\\Windows /s S: /f UEFI"
            vorschlag_fw "Das legt BCD und Bootmanager neu an; ein Eintrag im Boot-Menü der Firmware entsteht dabei meist von selbst. Bei BitLocker vorher den 48-stelligen Wiederherstellungsschlüssel bereithalten (Windows fragt danach)."
        fi
        if [ "$hat_linux" = 1 ] && [ -n "$LROOT" ]; then
            vorschlag "GRUB für UEFI im vorhandenen Linux neu installieren (EFI-Partition $ESP_DEV, Root $LROOT; eine eigene /boot-Partition vorher einhängen):"
            chroot_befehle "$LROOT" "$ESP_DEV" "grub-install --target=x86_64-efi --efi-directory=/boot/efi --bootloader-id=<Name>" "update-grub"
        fi
        [ "$hat_win" = 0 ] && [ "$hat_linux" = 0 ] && info "Zum Wiederherstellen der Startdateien muss ein installiertes System auf einer Platte des Rechners liegen (Windows oder Linux); auf $d wurde keines gefunden."
    fi
    # MBR-Platte: keine aktive Partition für Windows
    if [ "$pttype" = dos ] && [ "$hat_win" = 1 ] && [ "$hat_bootmgr" = 1 ] && [ "$aktiv" = 0 ] && [ -n "$BOOTMGR_DEV" ]; then
        vorschlag "Die Partition mit dem Windows-Bootmanager als aktiv markieren (ändert die Partitionstabelle, vorher die Sicherung unten anlegen):"
        befehl "sfdisk --activate $d $(partnr "$BOOTMGR_DEV")"
    fi

    # Passt das Plattenlayout zum Startmodus?
    if [ "$pttype" = gpt ]; then
        if [ "$modus" = UEFI ]; then
            if [ "$hat_esp" = 0 ] && { [ "$hat_win" = 1 ] || [ "$hat_linux" = 1 ] || [ "$hat_linuxboot" = 1 ]; }; then
                fehl "Auf $d gibt es keine EFI-Systempartition, der Rechner startet im UEFI-Modus – ohne sie startet nichts von dieser Platte."
                vorschlag "Eine neue EFI-Partition (FAT32, etwa 260 MiB) anlegen und den Bootloader dorthin installieren; das verlangt freien Platz auf der Platte und ändert die Partitionstabelle. Das ist ein größerer Eingriff: erst die Sicherung unten, dann Schritt für Schritt nach der Anleitung des Systems (Windows: Reparaturumgebung und diskpart, Linux: gdisk und grub-install im chroot)."
            fi
        else
            if [ "$hat_win" = 1 ]; then warn "Auf $d liegt Windows auf einer GPT-Platte, der Rechner wurde im BIOS-Modus gestartet: Windows startet von GPT nur im UEFI-Modus (in der Firmware auf UEFI umstellen)."
                vorschlag_fw "Nichts reparieren, sondern den Rechner im UEFI-Modus starten: in der Firmware den Start auf UEFI umstellen (Legacy/CSM aus) und den Stick im UEFI-Modus starten."; fi
            if [ "$hat_win" = 0 ] && { [ "$hat_linux" = 1 ] || [ "$hat_linuxboot" = 1 ]; } && [ "$hat_biosgrub" = 0 ]; then
                warn "Auf $d liegt Linux auf einer GPT-Platte ohne BIOS-Boot-Partition; im BIOS-Modus kann GRUB so nicht starten (nur im UEFI-Modus)."
                vorschlag_fw "Den Rechner im UEFI-Modus starten (Firmware umstellen). Im BIOS-Modus bräuchte die Platte eine BIOS-Boot-Partition (1 MiB, Typ ef02) vor der ersten Partition – ein Eingriff in die Partitionierung, den man nur mit Fachwissen macht."
            fi
        fi
    elif [ "$pttype" = dos ]; then
        if [ "$modus" = UEFI ] && { [ "$hat_win" = 1 ] || [ "$hat_linux" = 1 ]; } && [ "$hat_esp" = 0 ]; then
            warn "Auf $d liegt ein System auf einer MBR-Platte (ohne EFI-Partition), der Rechner wurde im UEFI-Modus gestartet: von dieser Platte startet der Rechner nur im Legacy-/CSM-Modus der Firmware."
            vorschlag_fw "Nichts reparieren, sondern den Rechner im Legacy-/CSM-Modus starten (Firmware umstellen) und den Stick so starten."
        fi
        if [ "$hat_win" = 1 ] && [ "$hat_bootmgr" = 1 ] && [ "$aktiv" = 0 ]; then
            fehl "Auf $d ist keine Partition als „aktiv“ markiert, Windows startet im BIOS-Modus nur von einer aktiven Partition."
        fi
        if [ -r "$d" ] && [ "$modus" = BIOS ]; then
            code=$(dd if="$d" bs=446 count=1 2>/dev/null | tr -d '\000' | wc -c)
            if [ "$code" -le 0 ]; then
                warn "Der MBR von $d enthält keinen Startcode – im BIOS-Modus kann von dieser Platte nichts starten."
                if [ "$hat_win" = 1 ]; then
                    vorschlag_fw "Den Startcode von Windows in der Reparaturumgebung neu schreiben:"
                    befehl "bootrec /fixmbr"
                    befehl "bootrec /fixboot"
                fi
                if [ "$hat_linux" = 1 ] && [ -n "$LROOT" ]; then
                    vorschlag "GRUB für das BIOS im vorhandenen Linux neu installieren (schreibt in den MBR von $d, vorher die Sicherung unten anlegen):"
                    chroot_befehle "$LROOT" "" "grub-install --target=i386-pc $d" "update-grub"
                fi
            fi
        fi
    fi

    [ "$esp_hat_windows" = 1 ] && esp_mit_windows=1
    # Sicherung vor jeder Reparatur dieser Platte (nur Text)
    if [ -s "$tmp/vs_platte" ]; then
        vorschlag "VOR jeder Reparatur auf $d eine Sicherung der Partitionstabelle und der ersten MiB anlegen, auf einem ANDEREN Datenträger (zum Beispiel einem zweiten USB-Stick oder der Datenpartition des Sticks, nie auf $d selbst), und die Reparatur nur fortsetzen, wenn alle Befehle ohne Fehler endeten:"
        [ "$pttype" = gpt ] && befehl "sgdisk --backup=<Sicherungsordner>/gpt-sicherung.bin $d"
        [ "$pttype" = dos ] && befehl "sfdisk -d $d > <Sicherungsordner>/mbr-sicherung.txt"
        befehl "dd if=$d of=<Sicherungsordner>/erste-mib.img bs=1M count=1"
        [ "$pttype" = gpt ] && info "Zurückspielen der GPT bei Bedarf: sgdisk --load-backup=<Sicherungsordner>/gpt-sicherung.bin $d. Die ersten MiB: dd if=<Sicherungsordner>/erste-mib.img of=$d bs=1M count=1 conv=notrunc."
        [ "$pttype" = dos ] && info "Zurückspielen der MBR-Tabelle bei Bedarf: sfdisk $d < <Sicherungsordner>/mbr-sicherung.txt. Die ersten MiB: dd if=<Sicherungsordner>/erste-mib.img of=$d bs=1M count=1 conv=notrunc."
        case "$verschl" in *bitlocker*) info "Auf $d liegt eine BitLocker-Partition: Vor Änderungen an Startdateien oder Partitionen den 48-stelligen Wiederherstellungsschlüssel bereithalten (Windows fragt danach; bei Änderungen an der Partition selbst ist ohne ihn nichts mehr zu retten)." ;; esac
        case "$verschl" in *luks*) info "Auf $d liegt eine LUKS-Partition: Vor Änderungen an der Partitionstabelle den Kopfbereich sichern (cryptsetup luksHeaderBackup <Gerät> --header-backup-file <Sicherungsordner>/luks-kopf.img); ohne Kennwort ist weder Prüfung noch Reparatur möglich." ;; esac
    fi
    if [ "$NF" = 0 ]; then
        if [ "$hat_win" = 1 ] || [ "$hat_linux" = 1 ] || [ "$hat_linuxboot" = 1 ]; then ok "Auf $d sieht alles startfähig aus (soweit von außen prüfbar)."
        else info "Auf $d wurde weder Windows noch Linux gefunden (Datenplatte oder nicht lesbar)."; fi
    fi
done < "$tmp/platten"

# ---- UEFI-Boot-Menü der Firmware -----------------------------------------------------------------------------------

if [ "$modus" = UEFI ] && [ -n "$eb" ]; then
    echo
    NF=0
    : > "$tmp/tote_nr"
    printf '%s\n' "$eb" | grep '^Boot[0-9A-Fa-f]\{4\}' | while read -r e; do
        g=$(printf '%s' "$e" | sed -n 's/.*HD([0-9]*,GPT,\([0-9A-Fa-f-]*\),.*/\1/p' | tr 'A-F' 'a-f')
        [ -n "$g" ] || continue
        if ! printf '%s\n' "$alle_partuuid" | grep -qx "$g"; then
            name=$(printf '%s' "$e" | sed 's/^Boot[0-9A-Fa-f]*\*\{0,1\} *//; s/[[:space:]]*HD(.*//')
            echo "[WARNUNG] Der Boot-Menü-Eintrag „$name“ der Firmware zeigt auf eine Partition, die es nicht mehr gibt (Platte getauscht oder Partition neu angelegt?)."
            printf '%s\n' "$e" | sed -n 's/^Boot\([0-9A-Fa-f]\{4\}\).*/\1/p' >> "$tmp/tote_nr"
        fi
    done > "$tmp/tote"
    [ -s "$tmp/tote" ] && cat "$tmp/tote"
    if [ -s "$tmp/tote_nr" ]; then
        vorschlag_fw "Tote Boot-Menü-Einträge aus der Firmware entfernen (ändert nur den Firmware-Speicher, nicht die Platte; mit einem neuen Eintrag lässt sich das wieder anlegen):"
        while read -r nr; do befehl "efibootmgr -b $nr -B"; done < "$tmp/tote_nr"
    fi
    if [ "$eintraege" = 0 ] && [ "$esp_mit_windows" = 1 ]; then
        echo "[WARNUNG] Die Firmware hat keine Boot-Menü-Einträge (Speicher zurückgesetzt?), die Windows-Bootdateien sind aber vorhanden. Mit bcdboot (Windows-Reparaturumgebung) oder efibootmgr (Linux) lässt sich der Eintrag neu anlegen."
        if [ -n "$ESPW_DEV" ]; then
            vorschlag_fw "Den Boot-Menü-Eintrag für Windows neu anlegen (ändert nur den Firmware-Speicher; EFI-Partition $ESPW_DEV):"
            befehl "efibootmgr -c -d /dev/$(lsblk -no PKNAME "$ESPW_DEV" 2>/dev/null | head -1) -p $(partnr "$ESPW_DEV") -L \"Windows Boot Manager\" -l '\\EFI\\Microsoft\\Boot\\bootmgfw.efi'"
        fi
    fi
fi

if [ -s "$tmp/vs_alle" ]; then
    echo
    info "Zu den Befunden oben gibt es Reparaturvorschläge. Es wurde nichts ausgeführt und nichts auf einen Datenträger geschrieben. Eine Reparatur bleibt ein Eingriff in das System des Besitzers: erst die Sicherung, dann der kleinste passende Schritt, danach neu prüfen."
fi
[ "$anzahl_platten" -gt 0 ] || echo "KEINE_DATENTRAEGER"
exit 0
