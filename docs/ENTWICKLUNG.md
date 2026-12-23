# Diagnostiker – Entwicklung und Bedienung (Notizen für Entwickler, Deutsch)

USB-Prüfstick für PCs und Notebooks unter Windows und Linux (Repair-Café, Seniorenhilfe). Schwerpunkt zuerst: Booten, Lesen der Platte,
Netzwerkverbindung. Der Stick wird unter Linux erstellt und lässt sich jederzeit aktualisieren.

**Stand:** Entwurf und Fundament. Das Prüfprogramm stammt aus einem Prototyp, der Stick-Manager und der Basisbau sind noch nicht gebaut.
Architektur und Reihenfolge: [ARCHITEKTUR.md](ARCHITEKTUR.md).

## Aufbau

```
src/Diagnostiker.Kern   Modul-Lader, Prozess-Ausführung, Bewertung, Sitzungsprotokoll
src/Diagnostiker.Tui    Oberfläche: Bildschirmoberfläche (Terminal.Gui) und einfache Textansicht (Spectre.Console)
module/<gruppe>/*.json  Prüfmodule als Manifeste (Befehl je Betriebssystem, Parameter, Bewertungsregeln)
tests/                  Einheitentests
docs/                   Architektur und weitere Dokumentation
```

## Prüfmodul-Manifest (Kurzreferenz)

- `schritte[]` mit `os` (`windows`/`linux`/leer), `befehl`, `argumente`, `admin`, `timeoutSekunden`, `kodierung`, `hinweis`.
- Platzhalter: `{module}` (Ordner `module/` des Sticks, für längere Skripte als Datei neben dem Manifest), `{werkzeuge}` (Werkzeugordner des laufenden Systems) und `{parametername}` (Dialogfragen aus `parameter[]`).
- `regeln[]`: `typ` = `enthaelt` | `regex` | `exitcode` | `exitcodeNicht`; `status` = `Ok`/`Info`/`Warnung`/`Fehler`; `meldung` = Klartext.
  Der schlimmste Status aller zutreffenden Regeln gewinnt, ohne Regel gilt `Info`.
- `zeigeAusgabe: true` übernimmt die Ausgabezeilen ins Ergebnis.
- Konvention: Skripte geben **Marker** aus (`GATEWAY_STUMM`, `DNS_FEHLER` …), die Regeln prüfen die Marker statt sprachabhängiger Ausgabe.

## Beta-Kennzeichnung

Module, deren wichtigster Prüfweg noch nicht an einem echten Gerät gelaufen ist, tragen **„[Beta]“ im Titel** (sichtbar in der Liste und im Bericht) und einen Satz am Anfang der Beschreibung, was fehlt. Stand 23.12.2026: `system.audio` (der Fehlerfall „stumm“ nur nachgebaut), `netz.sip-anruf` (Fehlerfälle nur an künstlichen Aufnahmen), `netz.sip-gegenprobe` (nur am Prüfstand) und die Reparaturvorschläge in `boot.startfaehigkeit` (Zeilen „Vorschlag (Beta, …)“, die Prüfung selbst ist davon nicht betroffen). Die Kennzeichnung wird entfernt, sobald der Weg an einem echten Gerät erlebt wurde; die Doku des Moduls nennt dann das Datum.

## Modul Ton (`system.audio`)

`module/system/audio.sh` (mit `audio-pipewire.py`, nur Standardbibliothek) prüft nur lesend, ohne Ton zu spielen: Audioserver (PipeWire über `pw-dump` und `pw-top -b`,
PulseAudio über `pactl`, sonst nur ALSA über `/proc/asound` und `amixer`), Standard-Ausgabe und -Aufnahme (stumm, Pegel 0, HDMI statt Lautsprecher) und je
Programm, ob der Strom wirklich Daten führt (Zustand „running“, aber Puffergröße 0 oder keine Verbindung zu einem Gerät). `pactl` wird nicht vorausgesetzt (auf frischem
Ubuntu mit PipeWire fehlt es). Für Programme, die über die Pulse-Schnittstelle von PipeWire arbeiten und stumm bleiben, nennt der Bericht `PULSE_LATENCY_MSEC=30`.
Tests: `AudioModulTests` (Attrappen für `pw-dump`, `pw-top`, `pactl`, `amixer`). Am echten PipeWire-System geprüft (Ausgabe und laufender Strom);
**der Fehlerfall „Strom angemeldet, aber stumm“ ist nur mit nachgebauter Ausgabe getestet**, am echten Gerät steht das noch aus. Windows: bisher übersprungen.
Grundlage für spätere Module (Prüfung der Internettelefonie, Mikrofon-/Lautsprechertest im Live-System).

## Modul Internettelefonie (`netz.sip`, Grundprüfung)

`module/netz/sip.sh [Server]` prüft ohne Administratorrechte und ohne anzurufen, warum ein Softphone am Router (zum Beispiel Fritz!Box) nicht klappt:
Auflösung des Servernamens (nur IPv6 ist eine Warnung, der Bericht nennt keine IPv6-Adressen), Ping, Weg zum Router (VPN-Schnittstelle = Warnung), weitere aktive
Schnittstellen wie `docker0`, Firewall (**maßgeblich ist `ENABLED=` in `/etc/ufw/ufw.conf`**, nicht `systemctl is-active ufw`, das auch bei ausgeschalteter Firewall „active“ meldet;
eingeschaltet = Warnung mit Regel nur für die Router-Adresse; firewalld; nftables/iptables nur mit Root lesbar, daher nur ein Hinweis), Programm auf UDP 5060 (`ss`),
laufende Softphones (über `/proc`) mit der Frage, ob sie `PULSE_LATENCY_MSEC` gesetzt haben, und Autostart-Einträge von Softphones. Der Server kommt aus einer Dialogfrage
(Standard `fritz.box`, nur Zeichen für Namen oder Adressen; keine Zugangsdaten, Rufnummern oder Benutzernamen werden abgefragt oder ausgegeben).
Tests: `SipModulTests` (Attrappen für `getent`, `ping`, `ip`, `ss`, `systemctl`; nachgebautes `/proc` und `/etc`). Am echten Rechner (Zoiper an einer Fritz!Box) geprüft,
auch die ufw-Falle. Der Testanruf mit Mitschnitt (`netz.sip-anruf`) und die Gegenprobe mit eigenem Client (`netz.sip-gegenprobe`) sind eigene Module, siehe unten. Windows: bisher übersprungen.

## Modul Ruhezustand (`system.ruhezustand`)

Linux (`module/system/ruhezustand.sh`, ohne Administratorrechte, schaltet nichts): Ist der Ruhezustand erlaubt (`sleep.target`/`suspend.target` gesperrt? `CanSuspend` von logind, sonst
`/sys/power/state`), welcher Schlafmodus (`mem_sleep`: s2idle gegen deep), **wer hält wach** (logind-Sperren der Art `block` mit „sleep“ = Warnung, nur „idle“ = Information,
die Tastenverwaltung der Sitzung und alle `delay`-Sperren sind normal; dazu die Energieverwaltung der Sitzung per D-Bus `org.freedesktop.PowerManagement`), **was darf wecken**
(USB-Geräte und Netzwerkkarten mit `power/wakeup=enabled`, Weckalarm der Systemuhr als Warnung), Einstellungen aus `logind.conf`, und aus dem Kernelprotokoll der letzten
sieben Tage Zahl der Ruhezustände, Dauer des letzten, **sofortiges Wiederaufwachen** (unter 2 Minuten, ab 3 Fällen Warnung) und Meldungen über fehlgeschlagenes Einschlafen.
Das Protokoll braucht Leserechte (Gruppe `systemd-journal`), sonst steht ein Hinweis da. Am echten Rechner geprüft, auch eine künstliche Sperre
(`systemd-inhibit --what=sleep …`, Wegwerftest).
Windows (`ruhezustand.ps1`, UTF-8 mit BOM, Administratorrechte): `powercfg /a`, `/requests`, `/waketimers`, `/devicequery wake_armed`, `/lastwake`. Weil `powercfg` übersetzt ausgibt,
wertet das Skript nur sprachunabhängige Merkmale aus (Zustandskürzel (S3)/(S0, Markierungen [PROCESS]/[SERVICE]/[DRIVER], Reihenfolge der Abschnitte in `/requests`).
**Die Windows-Seite lief am 23.12.2026 an einem echten Windows-11-Rechner** (Modern Standby ohne S3), ohne und mit künstlicher Systemanforderung und Weck-Timer. Dabei fanden sich drei Fehler, die auf Linux nicht prüfbar waren: typografische Anführungszeichen („ “ ”) beenden in PowerShell eine Zeichenkette (Test `Windows_Skript_enthaelt_keine_typografischen_Anfuehrungszeichen`), der Programmname des Weck-Timers enthielt den ganzen Satz, und ein leerer Aufwachverlauf wurde als Meldung ausgegeben. Nicht geprüft ist eine Windows-Sprache außer Deutsch.
Tests: `RuhezustandModulTests` (Attrappen für `systemctl`, `busctl`, `journalctl`; nachgebautes `/sys` und `/etc`).

## Modul Paketverwaltung (`system.pakete`)

Nur Linux mit apt (Debian, Ubuntu, Linux Mint), ohne Administratorrechte, ändert nichts: Abhilfen erscheinen nur als Vorschlag. Das Windows-Gegenstück ist ein Platzhalter („NUR_LINUX“). Aufbau:
`pakete.sh [online]` (Rahmen, dpkg, apt) und `pakete-quellen.py` (Auswertung der Quellen, nur Standardbibliothek). Der Parameter `online` (Standard `ja`) schaltet die Erreichbarkeitsprüfung der Server ein, sie baut nur
eine Verbindung auf und lädt nichts.
Geprüft werden: **Widersprüchliches `Signed-By`** je Quelle und Suite (Fehler, bei dem „apt update“ abbricht), **doppelte Einträge** (Warnung), fehlende, unlesbare oder abgelaufene **Schlüsseldateien**
(`gpg --show-keys` mit eigenem, leerem `GNUPGHOME`), **Release-Namen** aus einem früheren Upgrade (Systemquelle von Ubuntu oder Debian = Warnung, Fremdquelle = Information; eigene Suites wie `stable` zählen nicht),
**cdrom:** als Quelle, **trusted=yes**, **apt-key-Altlast** (`/etc/apt/trusted.gpg`), **Erreichbarkeit der Server** (alle nicht auflösbar heißt „kein Netz“, kein Fehler je Server; bei eingestelltem Proxy entfällt sie),
dazu `apt-get -o Debug::NoLocking=1 check` (läuft ohne Root, zeigt Quellen- und Abhängigkeitsfehler genau wie „apt update“), `dpkg --audit` (unterbrochene Vorgänge), `apt-mark showhold`, Alter der Paketlisten,
laufende Paketvorgänge (nur Hinweis: die Sperre ist dann normal) und freier Platz auf `/boot` (unter 150 MB) und `/` (unter 500 MB). Quellen werden aus `sources.list` und `sources.list.d/*.list|*.sources` gelesen
(Dateinamen wie bei apt: nur `[A-Za-z0-9_.-]`, Endung `.list` oder `.sources`), einzeilig und im deb822-Format, `Enabled: no` zählt nicht. Zugangsdaten in Adressen werden nie ausgegeben.
**Am echten apt geprüft:** Zwei Quellen mit verschiedenem `Signed-By` ergeben genau den Fehler „Conflicting values set for option Signed-By …“, und das Modul nennt dieselben Dateien. Dagegen meldet apt bei „einmal gesetzt, einmal nicht gesetzt“
**keinen Fehler** (in beiden Reihenfolgen nur „configured multiple times“), deshalb ist das nur ein Hinweis. Geprüft wird das laufende System, nicht ein eingebautes Linux auf der Platte (im Live-System also das Live-System).
Nicht abgedeckt: andere Paketverwaltungen (dnf, pacman …), Snap und Flatpak, das Löschen von Schlüsseln oder Quellen.
Tests: `PaketeModulTests` (24; nachgebautes `/etc`, `/var`, `/proc`, Attrappen für `apt-get`, `dpkg`, `apt-mark`, `df`, `gpg`, ein echter Lauscher auf dem Loopback für die Erreichbarkeit).

## Modul Testanruf (`netz.sip-anruf`)

Stufe 2 der Internettelefonie-Prüfung (Stufe 1 ist `netz.sip`, ohne Root). Nur Linux, **braucht Administratorrechte** (`tcpdump`; wie bei jedem Schritt mit `admin: true` läuft er nur, wenn der Diagnostiker mit `sudo` gestartet wurde)
und eine **ausdrückliche Bestätigung**: Der Parameter `bereit` (Standard „nein“) trägt die Anleitung („ja“ antworten, dann anrufen, annehmen, 10 Sekunden sprechen, auflegen); jede andere Antwort nimmt nichts auf.
Aufbau: `sip-anruf.sh <Server> <Sekunden> <bereit>` (Aufnahme) und `sip-anruf-auswertung.py` (Urteil).
**Aufnahme:** zwei `tcpdump` parallel (30 bis 600 Sekunden, Standard 120): SIP (Port 5060/5061, TCP und UDP) mit Inhalt und der Tonstrom **nur mit den ersten 56 Bytes je Paket**, also nie der Ton selbst.
`-Z root`, weil tcpdump sonst auf den Benutzer `tcpdump` wechselt und nicht in den Zwischenordner schreiben darf. Der Ordner (`mktemp -d`, Rechte 700) wird nach der Auswertung gelöscht, auch bei Abbruch.
Gleichzeitig läuft `pw-top -b` **als der ursprüngliche Benutzer** (`SUDO_USER` oder `PKEXEC_UID`, `runuser`, `XDG_RUNTIME_DIR`), denn Root sieht die PipeWire-Sitzung des Benutzers nicht.
**Urteil:** Anmeldung (REGISTER: 200, nur 401 = Zugangsdaten, 403 = abgelehnt oder von der Fritz!Box gesperrt), je Anruf der Ausgang (Antwortcodes übersetzt, besetzt und abgelehnt nur Hinweis, eingehender Anruf ohne Antwort des Programms = Fehler),
**Ton-Adresse im SDP** (richtig / Adresse einer anderen Schnittstelle wie docker0 mit deren Namen / unbekannt = wohl STUN oder ICE), Codec und **Ton je Richtung** aus den Ports des SDP (Paketzahlen, eine Richtung unter 5 Prozent oder unter 5 Paketen = Fehler,
unter 70 Prozent = Warnung, unter 50 Paketen kein Urteil). Fehlt der Ton zum Server und lief kein Programm mit Audiostrom, nennt das Urteil `PULSE_LATENCY_MSEC=30` (der Fall aus der Übergabe); lief einer, geht der Hinweis auf Mikrofon und Gerät.
**Datenschutz:** Der Bericht enthält keine Rufnummern, SIP-Benutzernamen, Call-IDs oder fremden Adressen, nur Zählwerte, Codes, Codec-Namen und die Schnittstelle der eigenen Adressen (Test prüft das). Der Mitschnitt selbst enthält Rufnummern und Benutzernamen und verlässt den Rechner nie.
**Geprüft:** Die Auswertung an künstlich gebauten Aufnahmen, die das **echte** `tcpdump -r` einliest (Ausgabeformat nicht nachgebaut); die Filter übersetzt `tcpdump -d`. **Am echten Gerät (23.12.2026, Zoiper, eingehender Anruf von einem anderen Telefon, Fritz!Box, G.722):** Aufnahme mit Root, `pw-top` als Benutzer unter `sudo` (der Strom des Programms heißt dort „Phone“), Anmeldung, Anrufablauf, Ton-Adresse und Ton je Richtung (594 und 599 Pakete in 12 Sekunden) stimmten, der Mitschnitt war danach gelöscht. Die rund 180 übrigen Pakete der Aufnahme (vermutlich RTCP) liegen nicht auf den Ports des SDP und werden bewusst nicht mitgezählt. **Nicht am echten Gerät erlebt:** alle Fehlerfälle (kein Ton in einer Richtung, Anmeldung scheitert, Ton-Adresse von Docker oder VPN, SIP über TLS); die Urteile dafür sind nur mit künstlichen Aufnahmen getestet. Das Live-System enthält weder `tcpdump` noch PipeWire-Werkzeuge: Das Modul prüft das Softphone des laufenden, installierten Linux; die Gegenprobe mit einem eigenen Client im Live-System (`baresip`) ist noch nicht gebaut.
Tests: `SipAnrufModulTests` (23, brauchen ein installiertes `tcpdump`).

## Modul Gegenprobe (`netz.sip-gegenprobe`)

Der Diagnostiker tritt selbst als Telefon auf (baresip, nur G.711, ohne Soundkarte: Testton aus einer erzeugten 8-kHz-WAV-Datei über das Modul `aufile`), meldet sich am Router an, ruft eine Nummer an und wertet den Verkehr mit derselben Auswertung wie der Testanruf aus (`sip-anruf.sh` läuft dafür im Hintergrund mit `DIAGNOSTIKER_SIP_OHNE_AUDIO=1`, weil pw-top hier nichts bringt). Klappt es, liegt der Fehler im Softphone des installierten Systems; sonst bei Router, Zugangsdaten, Firewall oder Netz.
**Zugangsdaten:** Benutzer, Kennwort und Ziel sind im Manifest `geheim` und kommen nur als Umgebungsvariablen `DIAGNOSTIKER_PARAM_*` ins Skript (nicht in Befehlszeile oder Protokoll). Sie stehen nur in der baresip-Konfiguration im Zwischenordner (700, Datei 600), der am Ende und bei Abbruch gelöscht wird; im Bericht stehen keine Rufnummern, Benutzernamen oder Kennwörter. Das Kennwort darf kein `"`, `\` und keinen Zeilenumbruch enthalten.
**Sperren:** Notrufnummern (110, 112, 911, 999, 116117, 19222, auch als +49/0049) und Nummern mit Zusatzkosten (0900, 0137, 0180, 0190, 118xx, 0700, 032) werden nie gewählt. Ohne ausdrückliches „ja“ geschieht nichts. Der Angerufene hört etwa 30 Sekunden einen Testton.
**Fehlversuche:** Scheitert Anmeldung oder Anruf mit einem Fehlercode, wird baresip nach spätestens etwa einer Sekunde beendet. Am Prüfstand (Wegwerf-Server mit Digest-Anmeldung, zwei Docker-Container) schickt baresip bei falschem Kennwort trotzdem rund 16 abgelehnte REGISTER in der ersten Sekunde; mit `regint=0` wären es nur zwei abgelehnte INVITE, aber ob eine echte Fritz!Box einen Anruf ohne vorherige Registrierung annimmt, ist ungeklärt (ein falscher Fehlschlag wäre schlimmer), daher bleibt die Registrierung an. **Nicht gemessen:** ob eine Fritz!Box danach das Telefon sperrt. Das Manifest rät, bei falschem Kennwort nicht mehrfach zu wiederholen.
**Geprüft:** `SipGegenprobeModulTests` (35 Tests, baresip und tcpdump als Attrappen: Eingabeprüfung, Notruf- und Zusatzkosten-Sperre, Zugangsdaten nur in der Zwischendatei mit Rechten 600, Abbruch nach dem ersten Fehlschlag, alles gelöscht). Am Prüfstand mit richtigem Kennwort (auch mit Sonderzeichen): Anmeldung, Anruf, G.711, die Auswertung zählte 1151 Pakete zum Server, der Prüfstand unabhängig genau 1151. **Nicht gegen eine echte Fritz!Box geprüft.** Im Live-System braucht das Modul `baresip-core`, `tcpdump` und `python3-minimal` in der Paketliste der Basis (siehe dort); das Stick-Abbild muss dafür neu gebaut werden.

## Reparaturvorschläge für Startprobleme (`boot.startfaehigkeit`, Vorschlagsmodus)

`module/boot/startfaehigkeit.sh` (nur lesend, Root im Live-System) gibt zu Befunden, für die ein Weg bekannt ist, einen Vorschlag aus: Zeilen `[INFO] Vorschlag (wird NICHT ausgeführt): …` und `[INFO]     Befehl: …`. **Das Skript führt nichts davon aus** und schreibt nichts auf Datenträger; ein Test prüft, dass im Skript keine Schreibbefehle außerhalb von Ausgabetext stehen, und dass ein Lauf ein GPT-Abbild unverändert lässt (Prüfsumme). Die Ausführung nach doppelter Bestätigung (Konzept in ARCHITEKTUR.md) ist **nicht gebaut**.
**Befunde mit Vorschlag:** GPT beschädigt (je nachdem, welche Kopie kaputt ist: `sgdisk -e`; sind beide Kopien kaputt oder fehlt die GPT ganz: TestDisk, kein Befehl, der etwas schreibt), Sicherungskopie der GPT nicht am Plattenende (`sgdisk -e`), MBR-Tabelle defekt (TestDisk), EFI-Partition leer oder ohne Bootloader oder BCD fehlt (Windows: `bcdboot` in der Reparaturumgebung; Linux: `grub-install` im chroot), EFI-Partition nicht FAT (neu formatieren, löscht den Inhalt) oder mit Dateisystemfehler (`fsck.fat`), Windows-Systemdateien fehlen (Reparaturumgebung: `sfc`, `DISM`), NTFS „nicht sauber“ oder nicht einhängbar (Windows prüfen lassen), Linux ohne Kernel, initramfs oder GRUB-Konfiguration (chroot), fstab mit fehlendem Laufwerk (berichtigen), ext-Dateisystem nicht sauber (`e2fsck`), MBR ohne Startcode (`bootrec` oder `grub-install --target=i386-pc`), keine aktive Partition (`sfdisk --activate`), tote oder fehlende Boot-Menü-Einträge der Firmware (`efibootmgr`), falscher Startmodus (Firmware umstellen, nichts reparieren).
**Sicherungshinweis:** Gehört zu einem Vorschlag eine Änderung auf der Platte, folgt je Datenträger ein Block mit den Sicherungsbefehlen (`sgdisk --backup` beziehungsweise `sfdisk -d`, dazu `dd` der ersten MiB, auf einen anderen Datenträger) und dem Zurückspielen; bei BitLocker der Hinweis auf den Wiederherstellungsschlüssel, bei LUKS auf `luksHeaderBackup`. Vorschläge, die nur den Firmware-Speicher, die Windows-Reparaturumgebung oder eine Einstellung betreffen, bekommen den Block nicht.
**Zusätzlich behoben:** Die GPT-Prüfung verließ sich auf „No problems found“ am Ende der `sgdisk -v`-Ausgabe; das steht auch dann, wenn sgdisk eine beschädigte Kopie aus der anderen ersetzt hat (Hauptkopf zerstört: „Main header: ERROR“ und trotzdem „No problems found“). Jetzt werden die vier Zeilen „Main/Backup header/partition table“ ausgewertet.
**Geprüft:** `StartVorschlagModulTests` (18 Tests, GPT-Fälle mit echten Abbilddateien und dem echten `sgdisk`; der vorgeschlagene Befehl `sgdisk -e` wird an einer Kopie ausgeführt und heilt Hauptkopf, Sicherungskopf und Haupt-Partitionstabelle wirklich), außerdem ein Lauf in einem Wegwerf-Container mit einem Loop-Gerät (GPT, FAT32, ext4): Befund, Vorschlag, Ausführung des Vorschlags am Abbild und erneute Prüfung ohne GPT-Meldung. **Nicht am echten Gerät geprüft:** alle Windows-Vorschläge (`bcdboot`, `sfc`, `DISM`, `bootrec`) sind Text nach der Dokumentation von Microsoft, nicht ausprobiert; ebenso `grub-install` im chroot und TestDisk.

## Aufbau des Sticks

```
basis/debian/   Live-System (Debian 13, live-build im Docker-Container): bauen.sh, Konfiguration
stick/          Stick-Abbild: bauen.sh (Datenpartition zusammenstellen), stick-erstellen.sh (läuft im Container), vorlage/ (Starter)
tests/boot/     Bootprüfung in QEMU/KVM (BIOS und UEFI mit Secure Boot)
```

Ablauf (Voraussetzung: Docker, .NET-SDK 10, für die Bootprüfung `qemu-system-x86` und `ovmf`):

```
basis/debian/bauen.sh                                      # Live-ISO nach build/out/
stick/bauen.sh [GiB]                                       # Stick-Abbild nach build/stick/ (schreibt auf kein Laufwerk)
tests/boot/boot-test.sh build/stick/diagnostiker-stick.img uefi-sb
```

## Stick-Manager

Fenster (Linux, Avalonia): `dotnet run --project src/Diagnostiker.StickGui` (siehe [AUSLIEFERUNG.md](AUSLIEFERUNG.md)). Die Eingabezeile:

Textoberfläche zum Erstellen des Sticks (nur unter Linux, Docker und .NET-SDK 10 nötig):

```
dotnet run --project src/Diagnostiker.Stick          # Menü: Laufwerke ansehen, Stick erstellen, Abbild bauen
dotnet run --project src/Diagnostiker.Stick -- laufwerke   # nur lesend: Laufwerke und ihre Eignung
```

Angeboten werden nur USB-Laufwerke zwischen 4 und 512 GiB, die das System nicht benutzt. Vor dem Schreiben muss der Gerätename
eingetippt werden, vor jedem Schritt wird erneut geprüft, und `stick/stick-erstellen.sh` prüft das Ziel im Container noch einmal selbst.
Tests: `tests/stick/laufwerk-test.sh` (Loop-Gerät statt echtem Stick) und `dotnet test`.

## Fremdwerkzeuge (Windows)

`werkzeuge/werkzeuge.lock.json` legt fest, welche Fremdprogramme der Stick mitbringt (zurzeit `smartctl.exe` aus smartmontools 7.5, GPL-2.0).
`werkzeuge/holen.sh` lädt sie, prüft GPG-Signatur und feste SHA-256-Summen und legt sie unter `cache/werkzeuge/` ab; `stick/staging.sh` ruft es auf.
Auf dem Stick liegen sie unter `werkzeuge/win-x64/`, dazu Lizenztext und Quelltext unter `werkzeuge/lizenzen/` und `werkzeuge/quellen/`.
Neue Versionen werden nie automatisch übernommen: neuen Eintrag mit geprüften Summen in die Sperrdatei schreiben.

## Bedienung des Prüfprogramms

Das Programm startet eine Bildschirmoberfläche im Textmodus (läuft auf der Linux-Konsole und in Windows-Konsolen, ohne Grafikmodus):
oben die Prüfungen mit Bewertung, darunter die Einzelheiten der markierten Prüfung (scrollbar), ganz unten die Tasten. Nur F6 bis F10 sind belegt: Die Linux-Textkonsole sendet für F1 bis F5 Folgen, die die Oberfläche nicht erkennt.

| Taste | Wirkung |
|---|---|
| Pfeiltasten, Enter | Prüfung wählen, ausführen |
| F6 | Schnellprüfung (alle harmlosen Standardtests), danach Zusammenfassung |
| F7 | Netzwerk verbinden (nur im Live-System, `nmtui`) |
| F8, F9 | Notiz zum Protokoll, Zusammenfassung |
| Tab | zwischen Liste (oben) und Einzelheiten (unten) wechseln (dort mit Bild-auf/Bild-ab blättern) |
| F10 | Beenden, der Bericht wird gespeichert |

`--text` startet die einfache Textansicht (Menü und fortlaufende Ausgabe), `--schnell` führt ohne Menü alle Schnellprüfungen aus.
Lässt sich die Bildschirmoberfläche nicht starten, folgt die einfache Textansicht von selbst. Im Live-System startet
`DIAGNOSTIKER_OBERFLAECHE=text` die Textansicht in tmux (Bild-auf blättert zurück).
Die Konsolenschrift von Linux hat keine Glyphen für ✔ ✘ ▲ ▼: Bewertungen stehen deshalb als Wörter ([OK], [FEHLER] …).

## Auslieferung

Fertige Pakete (signiert) entstehen mit `release/bauen.sh`; ein Stick lässt sich daraus ohne Docker erstellen (`paket-erstellen`). Format, Schlüssel und Ablauf:
[AUSLIEFERUNG.md](AUSLIEFERUNG.md). Lizenz: GPL-3.0 (siehe [LICENSE](../LICENSE)).

## Bauen und Testen

Voraussetzung: .NET-SDK 10.

```
dotnet test
dotnet run --project src/Diagnostiker.Tui -- --schnell --protokolle <ordner>
```
