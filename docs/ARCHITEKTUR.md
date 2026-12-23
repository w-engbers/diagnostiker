# Diagnostiker – Architektur (Entwurf)

Stand: 13.11.2026. Entwurf vor der Umsetzung, offene Punkte stehen am Ende.

## 1. Ziel

Ein USB-Stick mit Prüfwerkzeugen für PCs und Notebooks unter Windows und Linux (Repair-Café, Seniorenhilfe).
Schwerpunkte der ersten Ausbaustufe: **Booten, Lesen der Platte, Netzwerkverbindung.**

Anforderungen:
- Der Stick bootet per **BIOS und UEFI**, **Secure Boot bleibt eingeschaltet** (kein Schlüsseleintrag).
- Bei laufendem System des Prüflings startet die Oberfläche direkt vom Stick (Windows und Linux).
- Zeichenorientierte Oberfläche (Terminal.Gui, ohne Grafikmodus, scrollbare Bereiche; einfache Textansicht als Rückfall), deutsch, ein Protokoll je Sitzung.
- **Der Stick kann jederzeit neu erstellt und aktualisiert werden**, auch die verwendeten Werkzeuge.
- Standardwerkzeuge vor Eigenbau, ein Bauweg, der auf jedem Linux-Rechner läuft und nachvollziehbar ist.
- Eine Veröffentlichung ist eine **Option**, kein Ziel. Das Repo wird aber von Anfang an so geführt, als wäre es öffentlich.

Festlegung: **Der Stick wird nur unter Linux erstellt und aktualisiert.** Unter Windows läuft nur das Prüfprogramm vom fertigen Stick.

## 2. Die vier Teile

| Teil | Inhalt | Änderungshäufigkeit |
|---|---|---|
| **Prüfprogramm** | Kern, Oberfläche, Prüfmodule (JSON) | oft |
| **Werkzeuge** | Fremdprogramme je Betriebssystem (smartctl, iperf3 …) | beliebig, durch den Hersteller |
| **Basis** | Live-System (Kernel, Firmware, Pakete) | selten |
| **Stick-Manager** | Erstellen, Aktualisieren, Prüfen eines Sticks | neu |

Die Teile haben getrennte Versionen. Ein Update eines Teils darf die anderen nicht berühren.

## 3. Stick-Layout

GPT mit drei Partitionen. Alles außer dem erstmaligen Anlegen besteht aus gewöhnlichen Dateien (FAT32 und exFAT).

| Partition | Dateisystem | Label | Inhalt |
|---|---|---|---|
| 1 (1 MiB) | – | `BIOSBOOT` | GRUB-Kern für Legacy-BIOS |
| 2 | FAT32 | `DIAGBOOT` | Live-System, signierte UEFI-Kette (shim, GRUB, Kernel) |
| 3 | exFAT | `DIAGDATEN` | Prüfprogramm (win-x64, linux-x64), Module, Werkzeuge, Protokolle, Starter, `stick.json` |

`stick.json` auf `DIAGDATEN` hält die Versionen aller vier Teile, die Prüfsummen und das Erstelldatum. Daran erkennt der
Stick-Manager, was zu aktualisieren ist.

**Aktualisieren = Dateien kopieren.** Der Ordner `protokolle/` wird nie angefasst. Nur das Erstanlegen braucht Rohzugriff auf das Laufwerk.

**Erstellen ist ein Ablauf, keine Vorlage.** exFAT lässt sich nicht nachträglich vergrößern. Eine fertige Vorlage mit Datenpartition ginge daher
nur für eine feste Größe. Darum legt `stick/stick-erstellen.sh` den Stick jedes Mal neu an: GPT, `DIAGBOOT` aus dem ISO, GRUB für BIOS, dann `DIAGDATEN` auf den
restlichen Platz, dann die Dateien. Dasselbe Skript schreibt vorerst in eine Abbild-Datei (Prüfung in QEMU), später auf ein gewähltes Laufwerk.

## 4. Basis (Live-System)

- **Debian 13 „trixie“**, gebaut mit `live-build`. Begründung: Microsoft-signierte shim-Kette ohne Schlüsseleintrag, Firmware-Pakete
  (`non-free-firmware`) redistributierbar, bewährtes, deklaratives Werkzeug.
- Kernel aus den **Backports**, falls ein neueres Gerät sonst nicht läuft (Prüfen, Entscheidung offen).
- Die Basis steckt hinter einer Schnittstelle: ein Ordner `basis/<name>/` mit Paketliste, Bootparametern, Hooks und einem Bauskript.
  Ein Wechsel auf eine andere Distribution (zum Beispiel Ubuntu) ersetzt nur diesen Ordner.
- **Der Bau läuft in einem Debian-Container** (Podman oder Docker, privilegiert), nicht auf dem Wirtsrechner. Dadurch ist er unabhängig von
  dessen Distribution und braucht keine VM. Der Wirt braucht nur den Container, `sgdisk`, `mkfs.*`, `qemu-img`.
- Das Prüfprogramm wird **von `DIAGDATEN` gestartet** (Programm und Module), eine eingebaute Kopie im Abbild dient nur als Rückfall, wenn die Partition
  fehlt. So braucht ein Programmupdate kein neues Abbild. Umgesetzt in `diagnostiker-start`.

## 5. Werkzeuge und Aktualisierung

Alle Fremdwerkzeuge stehen in **einer** Datei, `werkzeuge.lock.json`, im Repo:
Name, Betriebssystem, Version, Quelladresse, SHA-256, Lizenz, Pfad auf dem Stick.

Der Stick-Manager kann:
1. **Herunterladen** der Werkzeuge nach Lock-Datei, Prüfsumme prüfen, in einen Zwischenspeicher (Cache) ablegen.
2. **Auf neuere Versionen prüfen** (Quelle konfigurierbar) und die Lock-Datei fortschreiben, mit Vorschau der Änderungen.
3. **Lizenzliste erzeugen** (Grundlage für Quellenangebot und Hinweise, falls veröffentlicht wird).

Bevorzugt werden Werkzeuge aus dem Betriebssystem oder dem Paketmanager (Linux) bzw. aus offiziellen Veröffentlichungen der Hersteller
(Windows). Nichts wird ohne Prüfsumme eingebunden.

## 6. Stick-Manager

Textoberfläche, derselbe Aufbau wie das Prüfprogramm (.NET, Spectre.Console, geteilter Kern). Funktionen:

- **Stick erstellen:** Laufwerk wählen (Modell, Größe, Name), Systemplatten werden nicht angeboten, doppelte Bestätigung, dann Abbild
  schreiben und `DIAGDATEN` vergrößern. Vorlage: ein fertiges Abbild, geschrieben mit Standardwerkzeugen (`dd`/`sfdisk`).
- **Stick aktualisieren:** erkennt den eingesteckten Stick, zeigt je Teil „aktuell/veraltet“, aktualisiert einzeln oder alles. Rührt `protokolle/` nicht an.
- **Werkzeuge:** siehe Abschnitt 5.
- **Abbild bauen:** startet den Container-Bau der Basis, zeigt Fortschritt und Ergebnis.
- **Selbsttest:** Prüfsummen auf dem Stick gegen `stick.json`.

Die Auslieferung als signiertes Paket (ohne Docker beim Anwender) ist in [AUSLIEFERUNG.md](AUSLIEFERUNG.md) beschrieben.

Root-Rechte nur dort, wo nötig (Schreiben des Laufwerks), über `sudo`/`pkexec`, nie für das ganze Programm.

## 7. Prüfprogramm (aus dem Prototyp übernommen)

Kern (`Diagnostiker.Kern`), Oberfläche (`Diagnostiker.Tui`), Prüfmodule als JSON-Manifeste (`module/`), Marker-Konvention für Bewertungsregeln,
ein Protokollordner je Sitzung (`session.json`, `bericht.md`, `roh/`). Siehe `ENTWICKLUNG.md` und `docs/PRUEFMODULE.md` (folgt).

## 8. Tests

- **Einheitentests** für Kern und Bewertung (`dotnet test`).
- **Bootprüfung automatisiert** mit QEMU/KVM und OVMF (auch mit Secure-Boot-Variante), serielle Konsole: das Abbild muss bis ins Menü starten.
- **Echte Hardware** nach festem Plan (alt, neu, Secure Boot, WLAN, NVMe, RAID/VMD), Ergebnisse im Repo als Tabelle.

## 9. Umsetzungsreihenfolge

Stand 13.11.2026: Schritt 1 und 2 erledigt, Schritt 3 im Wesentlichen (Stick-Abbild, `stick.json`, Start von `DIAGDATEN`, Test in QEMU).

1. **Fundament:** Repo, SDK, Tests unter Linux grün, `.gitignore`, Prüfprogramm baut für beide Systeme.
2. **Basisbau im Container:** Abbild reproduzierbar, QEMU-Bootprüfung.
3. **Stick-Layout und `stick.json`,** Abbild schreiben, Aktualisieren per Kopie.
4. **Stick-Manager** (erstellen, aktualisieren, Werkzeuge).
5. **Prüfmodule** ausbauen (Startfähigkeit des Prüflings, SMART für alle Platten, WLAN, Bluetooth, Akku, RAM/CPU).
6. **Echte Hardware,** Secure-Boot-Prüfung, Windows-Seite am Stick.

## 10. Offene Punkte und Risiken

- **Secure Boot auf neuen Rechnern:** Die Zertifikate der Microsoft-„UEFI CA 2011“ laufen aus, neuere Geräte vertrauen teils nur noch der CA 2023.
  Prüfen, ob die im Debian-shim enthaltene Signatur beide abdeckt. Nur an echten Geräten zu klären.
- **Podman oder Docker** ist auf dem Entwicklungsrechner noch nicht installiert. Fallback: Debian-`live-build` direkt im Chroot.
- **Kernel-Aktualität** der Basis (Backports) und **Firmware** für die neueste Hardware.
- **Herunterfahren:** Im Prototyp (VirtualBox) dauerte es rund 96 s, unter QEMU/KVM sind es 2 bis 3 s. Vermutlich ein Effekt der VirtualBox-Umgebung, auf echter Hardware zu prüfen.
- **Ersatz für „Stock-ISO plus Datenpartition“** (Basis-Update nur durch Austausch einer offiziellen ISO): Idee, nicht geprüft. Kleiner Test, ob sich
  Autostart und Paketumfang so erreichen lassen.
- **Lizenzen** der Werkzeuge und der Debian-Firmware, Quellenangebot, falls veröffentlicht wird.
- **Windows-Seite:** unsignierte EXE (SmartScreen), nur am echten Stick zu prüfen.
- **Idee Windows-Modul „Drucker“ (01.12.2026, vorgemerkt, nichts gebaut):** Für den Fehlerfall „der Drucker druckt nicht“ nur lesend in einem
  Bericht zeigen: eingerichtete Drucker, Treiber, Anschlüsse, Standarddrucker (samt Einstellung, ob Windows ihn selbst verwaltet), doppelte Einträge,
  Zustand des Druckdienstes, hängende Druckaufträge. Das bisherige Modul `umstieg.drucker` läuft nur im Live-System und beantwortet eine andere
  Frage (läuft der Drucker unter Linux?). Das meiste zeigt Windows selbst, aber an mehreren Stellen; der Nutzen wäre die Zusammenfassung.
  Vor dem Bau zu prüfen: ob es Fertiges gibt, das genügt, und welche Abfragen ohne Administratorrechte gehen. Der Bericht kann private Angaben
  enthalten (z. B. Netzwerkadressen, Rechnernamen).
- **Prüfmodule aus der Fehlersuche (Übergabe 21.12.2026):** (1) Ton `system.audio` – gebaut am 23.12.2026 (siehe ENTWICKLUNG.md), noch ohne Hardwaretest im Live-System
  (Mikrofonpegel, Testton nach Ansage). (2) Internettelefonie (SIP): **Grundprüfung `netz.sip` gebaut am 23.12.2026**; **Testanruf `netz.sip-anruf` gebaut am 23.12.2026** (Root und Bestätigung; mit einem echten eingehenden Anruf mit Zoiper geprüft, die Fehlerfälle nur an künstlichen Aufnahmen mit echtem `tcpdump -r`); **Gegenprobe `netz.sip-gegenprobe` gebaut am 23.12.2026** (eigener Client baresip, am Prüfstand mit Wegwerf-Server geprüft, noch nicht gegen eine echte Fritz!Box; das Stick-Abbild braucht dafür neue Pakete). Die Grundprüfung deckt ab: ohne Root (Firewall wirklich an – `ENABLED=` statt `is-active` –,
  Namensauflösung IPv4/IPv6, Lauscher auf UDP 5060, zusätzliche Schnittstellen), danach nach Bestätigung ein Testanruf mit Paketzählung je RTP-Richtung (Root, Mitschnitt
  nach der Auswertung löschen, im Bericht keine Rufnummern oder Benutzernamen), im Live-System als Gegenprobe ein eigener SIP-Client (`baresip`, Zugangsdaten nur zur
  Laufzeit). (3) Ruhezustand `system.ruhezustand` – gebaut am 23.12.2026 (Linux und Windows am Gerät geprüft, auch mit künstlichem Blocker und Weck-Timer) – und (4) Paketverwaltung `system.pakete` – gebaut am 23.12.2026 (doppelte Quellen, widersprüchliches `Signed-By`, `dpkg --audit` und mehr, nur lesend, siehe ENTWICKLUNG.md; Windows-Platzhalter,
  nur laufendes System, kein Reparieren).
- **Reparaturvorschläge für Startprobleme (23.12.2026, Konzept beschlossen; Stufen 1 und 2 gebaut, Stufe 3 nicht):** `boot.startfaehigkeit` gibt jetzt zu den Befunden Vorschläge mit Befehlen aus (nur Text, siehe ENTWICKLUNG.md „Reparaturvorschläge“). Die Ausführung (Stufe 3) ist weiter nicht gebaut. Ursprüngliches Konzept: Der Diagnostiker repariert heute nichts. Ein Reparaturweg soll
  in drei Stufen entstehen. (1) **Genaue Diagnose** (Bestehendes: `boot.startfaehigkeit`, `boot.windows-start`) mit einem Befund wie „EFI-Partition leer“ oder
  „Partitionstabelle beschädigt, Sicherungskopie am Plattenende vorhanden“. (2) **Reparaturvorschlag** mit Befehl und Erklärung, zunächst nur Anzeige. Mögliche Wege je Befund:
  UEFI Windows `bcdboot`, UEFI Linux `grub-install` und `update-grub` im chroot, altes BIOS `bootrec` beziehungsweise `grub-install`, GPT aus der Sicherungskopie
  (`sgdisk`), Dateisystem `fsck` beziehungsweise `chkdsk`. (3) **Ausführung nur nach doppelter Bestätigung:** erst Auswahl der Maßnahme nach Anzeige des Plans, dann eine
  zweite Bestätigung mit Eingabe des Laufwerksnamens. Vorher wird die Partitionstabelle samt den ersten Sektoren gesichert (`sfdisk -d`, `dd` der ersten MiB) und die
  Reparatur bricht ab, wenn die Sicherung nicht gelingt. **Verschlüsselte Laufwerke:** BitLocker: Startdateien auf der EFI-Partition liegen außerhalb der Verschlüsselung und
  lassen sich neu schreiben, danach fragt Windows meist den 48-stelligen Wiederherstellungsschlüssel ab (vorher warnen, Schlüssel bereithalten, Reparatur innerhalb der Windows-Partition
  nur mit Schlüssel). LUKS: ohne Kennwort ist weder Prüfung noch Reparatur möglich; bei defektem Kopfbereich nur aus einer Sicherung (`cryptsetup luksHeaderBackup`), die vorher
  angeboten werden sollte. Das bricht bewusst mit dem Grundsatz „nichts auf Datenträger schreiben“, deshalb nur mit ausdrücklicher Auswahl. Reihenfolge: zuerst den Vorschlagsmodus
  bauen, die Ausführung später gesondert entscheiden und an echten Defekten (Testabbild in QEMU, nie an einer fremden Platte) erproben.
