#!/usr/bin/env python3
"""Paketquellen von apt prüfen (nur lesend): doppelte Quellen, widersprüchliches Signed-By, fehlende oder
abgelaufene Schlüssel, Release-Namen nach einem Versions-Upgrade, Installationsmedium als Quelle, Quellen ohne
Signaturprüfung, apt-key-Altlasten und (wenn gewünscht) Erreichbarkeit der Server.

Aufruf: pakete-quellen.py <etc-Verzeichnis> <online: ja|nein> <Codename[,Codename...]>
Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]. Es wird nichts geschrieben oder geändert.
Zugangsdaten in Adressen (benutzer:kennwort@) werden nie ausgegeben.
"""
import concurrent.futures
import glob
import hashlib
import os
import re
import socket
import subprocess
import sys
import tempfile
import time
from urllib.parse import urlsplit

MAX_MELDUNGEN = 6          # je Art, der Rest wird nur gezählt
GUELTIGER_NAME = re.compile(r"^[A-Za-z0-9_.-]+$")
DEBIAN = {"stretch", "buster", "bullseye", "bookworm", "trixie", "forky", "duke"}
UBUNTU = {"xenial", "bionic", "focal", "jammy", "kinetic", "lunar", "mantic", "noble", "oracular", "plucky",
          "questing", "resolute"}
BEKANNT = DEBIAN | UBUNTU
SYSTEMSERVER = re.compile(r"(^|\.)(archive\.ubuntu\.com|security\.ubuntu\.com|ports\.ubuntu\.com|"
                          r"deb\.debian\.org|security\.debian\.org|ftp\.debian\.org|debian\.org|"
                          r"archive\.canonical\.com)$")


def ausgabe(marke, text):
    print("[%s] %s" % (marke, text))


def uri_normal(uri):
    u = uri.strip()
    if u.startswith("mirror+"):
        u = u[len("mirror+"):]
    t = urlsplit(u)
    if t.scheme and t.netloc:
        host = t.hostname or ""
        port = (":%d" % t.port) if t.port else ""
        return "%s://%s%s%s" % (t.scheme.lower(), host.lower(), port, t.path.rstrip("/"))
    return u.rstrip("/")


def uri_anzeige(uri):
    """Wie uri_normal, ohne Zugangsdaten (ohne Benutzer und Kennwort, ohne Abfrageteil)."""
    return uri_normal(uri) or "?"


def signed_tokens(wert):
    """Signed-By zerlegen: Pfade, Fingerabdrücke oder ein eingebetteter Schlüsselblock."""
    if wert is None:
        return None
    w = wert.strip()
    if not w:
        return None
    if "-----BEGIN PGP" in w:
        return ("eingebetteter Schlüssel (%s)" % hashlib.sha256(w.encode()).hexdigest()[:8],)
    return tuple(sorted(t for t in re.split(r"[\s,]+", w) if t))


def lese_einzeilig(pfad):
    eintraege = []
    try:
        zeilen = open(pfad, encoding="utf-8", errors="replace").read().splitlines()
    except OSError:
        return eintraege
    for z in zeilen:
        z = z.split("#", 1)[0].strip()
        if not z:
            continue
        m = re.match(r"^(deb|deb-src)\s+(.*)$", z)
        if not m:
            continue
        typ, rest = m.group(1), m.group(2)
        optionen = {}
        mo = re.match(r"^\[([^\]]*)\]\s*(.*)$", rest)
        if mo:
            for o in mo.group(1).split():
                if "=" in o:
                    k, v = o.split("=", 1)
                    optionen[k.rstrip("+-").lower()] = v
            rest = mo.group(2)
        teile = rest.split()
        if len(teile) < 2:
            continue
        uri, suite, komp = teile[0], teile[1], teile[2:]
        eintraege.append(dict(datei=pfad, typ=typ, uri=uri, suite=suite, komp=komp, aktiv=True,
                              signed=signed_tokens(optionen.get("signed-by")),
                              trusted=optionen.get("trusted", "").lower() in ("yes", "true", "1"),
                              unsicher=optionen.get("allow-insecure", "").lower() in ("yes", "true", "1")))
    return eintraege


def lese_deb822(pfad):
    eintraege = []
    try:
        zeilen = open(pfad, encoding="utf-8", errors="replace").read().splitlines()
    except OSError:
        return eintraege
    absaetze, akt = [], []
    for z in zeilen:
        if not z.strip():
            if akt:
                absaetze.append(akt)
                akt = []
        elif z.lstrip().startswith("#") and not z.startswith((" ", "\t")):
            continue
        else:
            akt.append(z)
    if akt:
        absaetze.append(akt)
    for a in absaetze:
        felder, letzter = {}, None
        for z in a:
            if z.startswith((" ", "\t")):
                if letzter is not None:
                    zusatz = z.strip()
                    felder[letzter] += "\n" + ("" if zusatz == "." else zusatz)
            elif ":" in z:
                k, v = z.split(":", 1)
                letzter = k.strip().lower()
                felder[letzter] = v.strip()
        uris = felder.get("uris", "").split()
        suites = felder.get("suites", "").split()
        typen = felder.get("types", "deb").split()
        komp = felder.get("components", "").split()
        if not uris or not suites:
            continue
        aktiv = felder.get("enabled", "yes").strip().lower() not in ("no", "false", "0")
        signed = signed_tokens(felder.get("signed-by"))
        trusted = felder.get("trusted", "").strip().lower() in ("yes", "true", "1")
        unsicher = felder.get("allow-insecure", "").strip().lower() in ("yes", "true", "1")
        for typ in typen:
            for uri in uris:
                for suite in suites:
                    eintraege.append(dict(datei=pfad, typ=typ, uri=uri, suite=suite, komp=komp, aktiv=aktiv,
                                          signed=signed, trusted=trusted, unsicher=unsicher))
    return eintraege


def alle_quellen(etc):
    dateien = []
    haupt = os.path.join(etc, "apt", "sources.list")
    if os.path.isfile(haupt):
        dateien.append((haupt, "list"))
    for p in sorted(glob.glob(os.path.join(etc, "apt", "sources.list.d", "*"))):
        n = os.path.basename(p)
        if not GUELTIGER_NAME.match(n) or not os.path.isfile(p):
            continue   # apt überspringt solche Dateien ebenfalls
        if n.endswith(".list"):
            dateien.append((p, "list"))
        elif n.endswith(".sources"):
            dateien.append((p, "sources"))
    eintraege = []
    for p, art in dateien:
        eintraege += lese_einzeilig(p) if art == "list" else lese_deb822(p)
    return dateien, eintraege


def kurz(pfad, etc):
    return pfad[len(etc):] if pfad.startswith(etc.rstrip("/") + "/") else pfad


def schluessel_pruefen(pfad, gnupg):
    """(Zustand, Text): Zustand 'ok', 'abgelaufen', 'bald', 'unlesbar' oder 'unbekannt'."""
    try:
        r = subprocess.run(["gpg", "--batch", "--no-default-keyring", "--show-keys", "--with-colons", pfad],
                           capture_output=True, text=True, timeout=10, env=dict(os.environ, GNUPGHOME=gnupg))
    except (OSError, subprocess.SubprocessError):
        return "unbekannt", ""
    pubs = [l.split(":") for l in r.stdout.splitlines() if l.startswith("pub:")]
    if r.returncode != 0 or not pubs:
        return "unlesbar", ""
    jetzt, gueltig, bald = time.time(), 0, 0
    for f in pubs:
        gueltigkeit = f[1] if len(f) > 1 else ""
        ablauf = int(f[6]) if len(f) > 6 and f[6].isdigit() else 0
        if gueltigkeit in ("e", "r") or (ablauf and ablauf < jetzt):
            continue
        gueltig += 1
        if ablauf and ablauf - jetzt < 30 * 86400:
            bald += 1
    if gueltig == 0:
        return "abgelaufen", ""
    if bald == gueltig:
        return "bald", ""
    return "ok", ""


def erreichbar(host, port):
    try:
        with socket.create_connection((host, port), timeout=4):
            return "ok"
    except socket.gaierror:
        return "dns"
    except ConnectionRefusedError:
        return "abgelehnt"
    except (socket.timeout, TimeoutError):
        return "zeit"
    except OSError:
        return "netz"


def main():
    etc, online = sys.argv[1], sys.argv[2].lower() in ("ja", "j", "yes", "y", "1", "true")
    aktuell = {c for c in (sys.argv[3] if len(sys.argv) > 3 else "").split(",") if c}
    dateien, alle = alle_quellen(etc)
    aktive = [e for e in alle if e["aktiv"]]
    probleme = 0

    if not dateien:
        ausgabe("INFO", "Es gibt keine Paketquellen-Dateien (sources.list oder sources.list.d).")
        return
    ausgabe("INFO", "Paketquellen: %d aktive Einträge in %d Dateien (%d weitere ausgeschaltet)."
            % (len(aktive), len({e["datei"] for e in aktive}), len(alle) - len(aktive)))

    # --- 1. widersprüchliches Signed-By (genau der Fehler, bei dem apt update abbricht) -------------------------------
    gruppen = {}
    for e in aktive:
        gruppen.setdefault((uri_normal(e["uri"]), e["suite"]), []).append(e)
    n = 0
    for (uri, suite), es in sorted(gruppen.items()):
        werte = {e["signed"] for e in es if e["signed"] is not None}
        ohne = [e for e in es if e["signed"] is None]
        dateien_text = "; ".join("%s: %s" % (kurz(e["datei"], etc), " ".join(e["signed"]) if e["signed"] else "(nichts angegeben)")
                                 for e in es)
        if len(werte) > 1:
            probleme += 1
            n += 1
            if n <= MAX_MELDUNGEN:
                ausgabe("FEHLER", "Widersprüchliches Signed-By für %s (%s): %s. Damit bricht „apt update“ mit "
                        "„Conflicting values set for option Signed-By“ ab, und es gibt keine Updates mehr. Abhilfe "
                        "(nur Vorschlag, nach Sicherung): Die Quelle nur in einer der Dateien behalten (in der anderen mit # "
                        "auskommentieren, bei .sources „Enabled: no“) oder in beiden denselben Schlüssel eintragen." %
                        (uri, suite, dateien_text))
        elif len(werte) == 1 and ohne and len(es) > 1:
            # Am echten apt geprüft: gesetzt/nicht gesetzt ergibt keinen Fehler (in keiner Reihenfolge), nur die Dopplungswarnung.
            ausgabe("INFO", "Für %s (%s) steht Signed-By nur in einem Teil der Einträge: %s. apt meldet dazu keinen Fehler; der "
                    "Eintrag ohne Signed-By vertraut allen Schlüsseln des gemeinsamen Schlüsselbunds." %
                    (uri, suite, dateien_text))
    if n > MAX_MELDUNGEN:
        ausgabe("WARNUNG", "… und %d weitere Quellen mit uneinheitlichem Signed-By." % (n - MAX_MELDUNGEN))
    if n == 0:
        ausgabe("OK", "Kein widersprüchliches Signed-By zwischen den Quellen.")

    # --- 2. doppelte Einträge -----------------------------------------------------------------------------------------
    zaehl = {}
    for e in aktive:
        for k in (e["komp"] or [""]):
            zaehl.setdefault((uri_normal(e["uri"]), e["suite"], k, e["typ"]), []).append(e["datei"])
    doppelt = [(k, d) for k, d in sorted(zaehl.items()) if len(d) > 1]
    for i, (k, d) in enumerate(doppelt):
        if i >= MAX_MELDUNGEN:
            break
        probleme += 1
        wo = ", ".join(sorted({kurz(x, etc) for x in d}))
        ausgabe("WARNUNG", "Die Quelle %s %s %s ist %d-mal eingetragen (%s). apt warnt dabei „configured multiple times“; "
                "einen der Einträge ausschalten (Vorschlag, nach Sicherung)." % (k[0], k[1], k[2], len(d), wo))
    if len(doppelt) > MAX_MELDUNGEN:
        ausgabe("WARNUNG", "… und %d weitere doppelte Quellen." % (len(doppelt) - MAX_MELDUNGEN))
    if not doppelt:
        ausgabe("OK", "Keine doppelten Quellen.")

    # --- 3. Schlüsseldateien ------------------------------------------------------------------------------------------
    pfade = sorted({t for e in aktive if e["signed"] for t in e["signed"] if t.startswith("/")})
    schl_probleme = 0
    if pfade:
        gnupg = tempfile.mkdtemp(prefix="diag-gnupg-")
        os.chmod(gnupg, 0o700)
        for p in pfade:
            if not os.path.isfile(p):
                schl_probleme += 1
                wer = sorted({kurz(e["datei"], etc) for e in aktive if e["signed"] and p in e["signed"]})
                ausgabe("FEHLER", "Die Schlüsseldatei %s fehlt (verlangt von %s): „apt update“ meldet für diese Quelle "
                        "einen Fehler wegen der Signatur. Abhilfe: Schlüssel neu holen, oder die Quelle ausschalten, wenn "
                        "das Programm nicht mehr installiert ist." % (p, ", ".join(wer)))
                continue
            zustand, _ = schluessel_pruefen(p, gnupg)
            if zustand == "abgelaufen":
                schl_probleme += 1
                ausgabe("WARNUNG", "Der Schlüssel in %s ist abgelaufen oder widerrufen: Updates aus dieser Quelle werden "
                        "mit „EXPKEYSIG“ oder „not signed“ abgelehnt. Abhilfe: neuen Schlüssel des Anbieters holen." % p)
            elif zustand == "bald":
                ausgabe("INFO", "Der Schlüssel in %s läuft in weniger als 30 Tagen ab." % p)
            elif zustand == "unlesbar":
                schl_probleme += 1
                ausgabe("WARNUNG", "Die Schlüsseldatei %s lässt sich nicht lesen (kein gültiger Schlüsselbund)." % p)
        subprocess.run(["rm", "-rf", gnupg], check=False)
        probleme += schl_probleme
        if schl_probleme == 0:
            ausgabe("OK", "Die %d verwendeten Schlüsseldateien sind vorhanden und gültig." % len(pfade))

    # --- 4. Release-Namen nach einem Upgrade ----------------------------------------------------------------------------
    alt = {}
    if aktuell:
        for e in aktive:
            m = re.match(r"^([a-z]+)(?:-(?:updates|security|backports|proposed))?$", e["suite"])
            if m and m.group(1) in BEKANNT and m.group(1) not in aktuell:
                alt.setdefault((e["datei"], m.group(1), e["suite"], uri_anzeige(e["uri"])), True)
        for i, ((datei, name, suite, uri), _) in enumerate(sorted(alt.items())):
            if i >= MAX_MELDUNGEN:
                break
            host = urlsplit(uri).hostname or ""
            if SYSTEMSERVER.search(host):
                probleme += 1
                ausgabe("WARNUNG", "Systemquelle %s in %s nennt „%s“, das System ist aber „%s“: Nach dem Versions-Upgrade wurde "
                        "sie nicht angepasst. Vorschlag: auf „%s“ ändern." % (uri, kurz(datei, etc), suite, "/".join(sorted(aktuell)),
                                                                          sorted(aktuell)[0]))
            else:
                ausgabe("INFO", "Die Quelle %s in %s nennt „%s“, das System ist „%s“. Oft ein Überbleibsel eines Upgrades; "
                        "es läuft trotzdem, solange der Anbieter diese Version weiter pflegt. Meldet „apt update“ dazu 404 "
                        "oder „no Release file“, ist das die Ursache." % (uri, kurz(datei, etc), suite, "/".join(sorted(aktuell))))
        if len(alt) > MAX_MELDUNGEN:
            ausgabe("INFO", "… und %d weitere Quellen mit anderem Release-Namen." % (len(alt) - MAX_MELDUNGEN))
        if not alt:
            ausgabe("OK", "Alle Quellen nennen den Release-Namen des Systems (%s) oder keinen Release-Namen." % "/".join(sorted(aktuell)))

    # --- 5. Installationsmedium, ungeprüfte Quellen --------------------------------------------------------------------
    for e in aktive:
        if e["uri"].lower().startswith("cdrom:"):
            probleme += 1
            ausgabe("WARNUNG", "In %s steht das Installationsmedium (cdrom:) als Quelle. Ohne eingelegtes Medium bricht „apt update“ ab; "
                    "den Eintrag ausschalten (Vorschlag)." % kurz(e["datei"], etc))
    unsicher = sorted({"%s (%s)" % (uri_anzeige(e["uri"]), kurz(e["datei"], etc)) for e in aktive if e["trusted"] or e["unsicher"]})
    for u in unsicher[:MAX_MELDUNGEN]:
        probleme += 1
        ausgabe("WARNUNG", "Die Quelle %s wird ohne Prüfung der Signatur benutzt (trusted=yes oder allow-insecure): Pakete werden nicht auf "
                "Echtheit geprüft." % u)

    # --- 6. apt-key-Altlast -----------------------------------------------------------------------------------------
    alt_bund = os.path.join(etc, "apt", "trusted.gpg")
    try:
        if os.path.getsize(alt_bund) > 64:
            gnupg = tempfile.mkdtemp(prefix="diag-gnupg-")
            os.chmod(gnupg, 0o700)
            try:
                r = subprocess.run(["gpg", "--batch", "--no-default-keyring", "--show-keys", "--with-colons", alt_bund],
                                   capture_output=True, text=True, timeout=10, env=dict(os.environ, GNUPGHOME=gnupg))
                anzahl = sum(1 for l in r.stdout.splitlines() if l.startswith("pub:"))
            except (OSError, subprocess.SubprocessError):
                anzahl = 0
            subprocess.run(["rm", "-rf", gnupg], check=False)
            ausgabe("INFO", "Alter gemeinsamer Schlüsselbund %s (apt-key)%s: Diese Schlüssel gelten für ALLE Quellen. Neue Programme nutzen "
                    "stattdessen Signed-By je Quelle. Bei Gelegenheit nicht mehr benötigte Schlüssel entfernen." %
                    (kurz(alt_bund, etc), (" mit %d Schlüsseln" % anzahl) if anzahl else ""))
    except OSError:
        pass

    # --- 7. Erreichbarkeit ----------------------------------------------------------------------------------------------
    proxy = False
    for p in glob.glob(os.path.join(etc, "apt", "apt.conf")) + glob.glob(os.path.join(etc, "apt", "apt.conf.d", "*")):
        try:
            if re.search(r"Acquire::[A-Za-z:]*Proxy", open(p, encoding="utf-8", errors="replace").read()):
                proxy = True
        except OSError:
            pass
    if not online:
        ausgabe("INFO", "Erreichbarkeit der Server wurde nicht geprüft (ausgeschaltet).")
    elif proxy:
        ausgabe("INFO", "Für apt ist ein Proxy eingestellt: Die Erreichbarkeit der Server wird nicht direkt geprüft.")
    else:
        ziele = {}
        for e in aktive:
            u = e["uri"][len("mirror+"):] if e["uri"].startswith("mirror+") else e["uri"]
            t = urlsplit(u)
            if t.scheme in ("http", "https", "ftp") and t.hostname:
                port = t.port or {"http": 80, "https": 443, "ftp": 21}[t.scheme]
                ziele.setdefault((t.hostname, port), []).append(e)
        liste = sorted(ziele)[:20]
        if liste:
            with concurrent.futures.ThreadPoolExecutor(max_workers=8) as ex:
                erg = dict(zip(liste, ex.map(lambda z: erreichbar(*z), liste)))
            if all(v == "dns" for v in erg.values()):
                ausgabe("INFO", "Keine der %d Quellen-Adressen ließ sich auflösen: Der Rechner hat wohl kein Netz oder keinen Namensdienst. "
                        "Erreichbarkeit der Server daher nicht beurteilbar." % len(liste))
            else:
                schlecht = [(z, v) for z, v in sorted(erg.items()) if v != "ok"]
                grund = {"dns": "Name nicht auflösbar", "abgelehnt": "Verbindung abgelehnt", "zeit": "keine Antwort (Zeitüberschreitung)",
                         "netz": "Netz nicht erreichbar"}
                for (host, port), v in schlecht:
                    probleme += 1
                    wer = sorted({kurz(e["datei"], etc) for e in ziele[(host, port)]})
                    ausgabe("WARNUNG", "Der Server %s (Port %d) ist nicht erreichbar: %s. Betrifft: %s. „apt update“ meldet dazu Fehler "
                            "oder Zeitüberschreitung." % (host, port, grund[v], ", ".join(wer)))
                if not schlecht:
                    ausgabe("OK", "Alle %d Server der Paketquellen sind erreichbar (nur die Verbindung geprüft, nicht der Inhalt)." % len(liste))

    if probleme == 0:
        ausgabe("OK", "Die Paketquellen sehen unauffällig aus.")


if __name__ == "__main__":
    main()
