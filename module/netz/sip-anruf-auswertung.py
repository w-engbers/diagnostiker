#!/usr/bin/env python3
"""Testanruf auswerten: SIP-Ablauf, Adressen im SDP, Ton je Richtung (RTP) und Audioströme (pw-top).

Aufruf: sip-anruf-auswertung.py <sip.txt> <rtp.txt> <adressen.txt> <server-ip> <eigene-ip> <pwtop.txt|-> <dauer>
  sip.txt      Ausgabe von `tcpdump -nn -tt -A -r`   (nur SIP, Port 5060/5061)
  rtp.txt      Ausgabe von `tcpdump -nn -tt -q -r`   (nur Köpfe, kein Ton)
  adressen.txt je Zeile "<IPv4-Adresse> <Schnittstelle>" (alle Adressen dieses Rechners)
Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER].

Datenschutz: Es wird nie Rohtext ausgegeben. Rufnummern, SIP-Benutzernamen, Call-IDs und fremde Adressen erscheinen
nicht im Bericht, nur Zählwerte, Antwortcodes, Codec-Namen und die Schnittstelle eigener Adressen.
"""
import re
import sys
from collections import OrderedDict

KOPF = re.compile(r"^(\d+\.\d+) IP (\d+\.\d+\.\d+\.\d+)\.(\d+) > (\d+\.\d+\.\d+\.\d+)\.(\d+): (.*)$")
METHODE = re.compile(r"(?:^|[^A-Za-z])(INVITE|ACK|BYE|CANCEL|REGISTER|OPTIONS|NOTIFY|SUBSCRIBE|MESSAGE|INFO|UPDATE|PRACK|REFER)"
                     r" (?:sip|sips|tel):")
ANTWORT = re.compile(r"SIP/2\.0 (\d{3})")
CSEQ = re.compile(r"^CSeq:\s*\d+\s+([A-Z]+)", re.M)
CALLID = re.compile(r"^(?:Call-ID|i):\s*(\S+)", re.M | re.I)
SDP_C = re.compile(r"^c=IN IP4 (\S+)", re.M)
SDP_M = re.compile(r"^m=audio (\d+) RTP/AVP ([\d ]+)", re.M)
SDP_MAP = re.compile(r"^a=rtpmap:(\d+) ([A-Za-z0-9._-]+)/", re.M)
CODECS = {"0": "PCMU (G.711 µ-law)", "3": "GSM", "4": "G.723", "8": "PCMA (G.711 A-law)", "9": "G.722", "18": "G.729"}
CODE_TEXT = {
    400: "fehlerhafte Anfrage", 401: "Anmeldung verlangt", 403: "verboten (Zugangsdaten falsch oder der Router sperrt das Gerät)",
    404: "Rufnummer nicht gefunden", 407: "Anmeldung am Vermittler verlangt", 408: "keine Antwort (Zeitüberschreitung)",
    480: "Teilnehmer nicht erreichbar", 484: "Rufnummer unvollständig", 486: "besetzt", 487: "Anruf abgebrochen",
    488: "Medienvereinbarung abgelehnt (der Codec passt nicht)", 500: "Fehler beim Router", 503: "Dienst nicht verfügbar",
    603: "abgelehnt", 606: "nicht akzeptabel",
}
FRITZ_SPERRE = ("Die Fritz!Box sperrt IP-Telefone nach mehreren fehlgeschlagenen Anmeldungen zeitweise (Ereignisse der Fritz!Box ansehen, "
                "Kennwort und Benutzername des IP-Telefons prüfen).")


def ausgabe(marke, text):
    print("[%s] %s" % (marke, text))


def pakete_lesen(pfad):
    pakete, akt = [], None
    try:
        zeilen = open(pfad, encoding="utf-8", errors="replace").read().splitlines()
    except OSError:
        return pakete
    for z in zeilen:
        m = KOPF.match(z)
        if m:
            akt = dict(t=float(m.group(1)), src=m.group(2), sport=int(m.group(3)), dst=m.group(4), dport=int(m.group(5)),
                       text=m.group(6) + "\n")
            pakete.append(akt)
        elif akt is not None:
            akt["text"] += z + "\n"
    return pakete


def rtp_lesen(pfad):
    erg = []
    try:
        zeilen = open(pfad, encoding="utf-8", errors="replace").read().splitlines()
    except OSError:
        return erg
    for z in zeilen:
        m = re.match(r"^(\d+\.\d+) IP (\d+\.\d+\.\d+\.\d+)\.(\d+) > (\d+\.\d+\.\d+\.\d+)\.(\d+): UDP, length (\d+)", z)
        if m:
            erg.append((float(m.group(1)), m.group(2), int(m.group(3)), m.group(4), int(m.group(5)), int(m.group(6))))
    return erg


def pwtop_lesen(pfad):
    """{Name: dict(laeuft=Zahl der Messungen mit Daten, err=höchster Fehlerzähler)} nur für Programm-Ströme (Marke = oder +)."""
    ergebnis = {}
    if not pfad or pfad == "-":
        return None
    try:
        zeilen = open(pfad, encoding="utf-8", errors="replace").read().splitlines()
    except OSError:
        return None
    gesehen = False
    for z in zeilen:
        t = z.split()
        if len(t) < 10 or t[0] == "S" or not t[1].isdigit() or not t[2].isdigit() or not t[3].isdigit() or not t[8].isdigit():
            continue
        gesehen = True
        marke = [i for i, w in enumerate(t[9:], 9) if w in ("=", "+")]
        if not marke:
            continue
        name = " ".join(t[marke[0] + 1:]) or "?"
        e = ergebnis.setdefault(name, dict(laeuft=0, err=0))
        if t[0] == "R" and int(t[2]) > 0:
            e["laeuft"] += 1
        e["err"] = max(e["err"], int(t[8]))
    return ergebnis if gesehen else None


def main():
    sip_pfad, rtp_pfad, adr_pfad, server, eigen, top_pfad = sys.argv[1:7]
    dauer = int(sys.argv[7]) if len(sys.argv) > 7 and sys.argv[7].isdigit() else 0
    adressen = {}
    try:
        for z in open(adr_pfad, encoding="utf-8", errors="replace").read().splitlines():
            t = z.split()
            if len(t) >= 2:
                adressen[t[0]] = t[1]
    except OSError:
        pass
    sip = pakete_lesen(sip_pfad)
    rtp = rtp_lesen(rtp_pfad)
    top = pwtop_lesen(top_pfad)

    tls = sum(1 for p in sip if p["dport"] == 5061 or p["sport"] == 5061)
    nachrichten = []
    for p in sip:
        text = p["text"]
        m = METHODE.search(text)
        a = ANTWORT.search(text)
        if not m and not a:
            continue
        cid = CALLID.search(text)
        cs = CSEQ.search(text)
        nachrichten.append(dict(p=p, methode=m.group(1) if m else None, code=int(a.group(1)) if (a and not m) else None,
                                cseq=cs.group(1) if cs else None, cid=cid.group(1) if cid else "?",
                                vom_server=(p["src"] == server), text=text))

    ausgabe("INFO", "Die Aufnahme von %d Sekunden enthält %d SIP-Nachrichten und %d Pakete des Tonstroms."
            % (dauer, len(nachrichten), len(rtp)))

    if not nachrichten:
        if tls:
            ausgabe("INFO", "Es lief SIP über TLS (Port 5061): Der Inhalt ist verschlüsselt und lässt sich nicht lesen. Die Auswertung des Anrufablaufs entfällt.")
        else:
            ausgabe("WARNUNG", "Während der Aufnahme wurde kein SIP-Verkehr mit dem Server gesehen. Mögliche Gründe: es wurde nicht angerufen, das Softphone "
                    "ist an einem anderen Server (anderer Name oder Adresse als eingegeben) oder an einer anderen Schnittstelle angemeldet, oder es nutzt "
                    "einen anderen Port als 5060.")
        # Ton trotzdem auswerten, falls vorhanden

    # --- Anmeldung ----------------------------------------------------------------------------------------------------
    regs = OrderedDict()
    for n in nachrichten:
        if n["methode"] == "REGISTER":
            regs.setdefault(n["cid"], set())
        elif n["code"] is not None and n["cseq"] == "REGISTER":
            regs.setdefault(n["cid"], set()).add(n["code"])
    if regs:
        codes = set().union(*regs.values())
        if 200 in codes:
            ausgabe("OK", "Anmeldung am Router (REGISTER) wurde bestätigt (200 OK).")
        elif 403 in codes:
            ausgabe("FEHLER", "Die Anmeldung am Router wurde mit 403 abgelehnt. " + FRITZ_SPERRE)
        elif codes and codes <= {401, 407}:
            ausgabe("FEHLER", "Die Anmeldung am Router wird nur mit „Anmeldung verlangt“ (401) beantwortet und nie bestätigt: Zugangsdaten falsch. " + FRITZ_SPERRE)
        elif codes:
            ausgabe("WARNUNG", "Die Anmeldung am Router wurde mit Code %s beantwortet, nicht mit 200." % ", ".join(str(c) for c in sorted(codes)))
        else:
            ausgabe("WARNUNG", "Das Softphone hat sich angemeldet (REGISTER), vom Router kam aber keine Antwort.")

    # --- Anrufe -------------------------------------------------------------------------------------------------------
    anrufe = OrderedDict()
    for n in nachrichten:
        if n["cseq"] == "REGISTER" or n["methode"] == "REGISTER":
            continue
        if n["methode"] == "INVITE":
            a = anrufe.setdefault(n["cid"], dict(richtung="ein" if n["vom_server"] else "aus", codes=[], ack=False, bye=False,
                                                 cancel=False, antwort_von_uns=False, t0=n["p"]["t"], unsere_sdp=[], server_sdp=[]))
        a = anrufe.get(n["cid"])
        if a is None:
            continue
        if n["methode"] == "ACK":
            a["ack"] = True
        elif n["methode"] == "BYE":
            a["bye"] = True
        elif n["methode"] == "CANCEL":
            a["cancel"] = True
        elif n["code"] is not None and n["cseq"] == "INVITE":
            if (a["richtung"] == "aus") == n["vom_server"]:
                a["codes"].append(n["code"])
            else:
                a["antwort_von_uns"] = True
                a["codes"].append(n["code"])
        # SDP (Adressen, Ports, Codecs) je Seite
        if "m=audio" in n["text"]:
            c = SDP_C.search(n["text"])
            m = SDP_M.search(n["text"])
            if m:
                maps = {k: v for k, v in SDP_MAP.findall(n["text"])}
                eintrag = dict(addr=c.group(1) if c else "", port=int(m.group(1)), pts=m.group(2).split(), maps=maps,
                               anfrage=n["methode"] == "INVITE", code=n["code"])
                (a["server_sdp"] if n["vom_server"] else a["unsere_sdp"]).append(eintrag)

    own_ports, srv_ports = set(), set()
    uebersicht = []
    n_anrufe = 0
    for cid, a in anrufe.items():
        n_anrufe += 1
        for e in a["unsere_sdp"]:
            own_ports.add(e["port"])
        for e in a["server_sdp"]:
            srv_ports.add(e["port"])
        finale = [c for c in a["codes"] if c >= 200]
        letzte = finale[-1] if finale else None
        wer = "ausgehend" if a["richtung"] == "aus" else "eingehend"
        if n_anrufe > 3:
            continue
        nr = "Anruf %d (%s)" % (n_anrufe, wer)
        if letzte == 200:
            ausgabe("OK", "%s: %s (200 OK)%s%s." % (
                nr, "vom Router beziehungsweise Gegenüber angenommen" if a["richtung"] == "aus" else "vom Softphone angenommen",
                ", ACK gesehen" if a["ack"] else "", ", beendet (BYE)" if a["bye"] else ""))
        elif letzte in (486, 487, 603):
            ausgabe("INFO", "%s: %s (%d)." % (nr, CODE_TEXT[letzte], letzte))
        elif letzte is not None:
            text = CODE_TEXT.get(letzte, "Fehlercode")
            zusatz = " " + FRITZ_SPERRE if letzte == 403 else ""
            ausgabe("FEHLER", "%s scheitert mit Code %d: %s.%s" % (nr, letzte, text, zusatz))
        elif a["richtung"] == "ein" and not a["antwort_von_uns"]:
            ausgabe("FEHLER", "%s: Der Anruf kam beim Rechner an, das Programm hat nicht geantwortet. Häufige Ursachen: eine wirklich eingeschaltete Firewall "
                    "(Prüfung „Internettelefonie“ zeigt, ob ufw an ist), das Programm lauscht nicht auf dem SIP-Port oder es ist gar nicht gestartet." % nr)
        elif a["cancel"]:
            ausgabe("INFO", "%s: wurde vor der Annahme abgebrochen (CANCEL)." % nr)
        else:
            ausgabe("WARNUNG", "%s: Es kam keine endgültige Antwort, der Anruf wurde nie angenommen oder abgelehnt (nur Zwischenmeldungen: %s)."
                    % (nr, ", ".join(str(c) for c in sorted(set(a["codes"]))) or "keine"))
    if n_anrufe > 3:
        ausgabe("INFO", "… und %d weitere Anrufe in der Aufnahme." % (n_anrufe - 3))
    if nachrichten and n_anrufe == 0:
        ausgabe("INFO", "Es wurde kein Anruf gesehen (kein INVITE): Während der Aufnahme wurde nicht telefoniert, oder der Anruf lief an einem anderen Server.")

    # --- Adresse im SDP (wohin soll der Ton geschickt werden?) --------------------------------------------------------------
    pruefen = set()
    for a in anrufe.values():
        for e in a["unsere_sdp"]:
            pruefen.add(e["addr"])
    for addr in sorted(pruefen):
        if not addr:
            continue
        if addr == eigen:
            ausgabe("OK", "Das Softphone nennt dem Router die richtige eigene Adresse für den Ton (die der Verbindung zum Server).")
        elif addr == "0.0.0.0":
            ausgabe("INFO", "Das Softphone meldet im SDP die Adresse 0.0.0.0 (Anruf gehalten oder Ton ausgeschaltet).")
        elif addr in adressen:
            ausgabe("WARNUNG", "Das Softphone nennt dem Router als Ton-Adresse die Adresse der Schnittstelle „%s“ statt der Schnittstelle zum Server: "
                    "Der Router schickt den Ton dann ins Leere (typisch bei Docker, VPN oder virtuellen Netzen). Im Softphone die richtige Netzschnittstelle "
                    "einstellen oder die zusätzliche Schnittstelle abschalten." % adressen[addr])
        else:
            ausgabe("INFO", "Das Softphone nennt eine Ton-Adresse, die keiner Schnittstelle dieses Rechners gehört (wahrscheinlich eine per STUN/ICE "
                    "ermittelte öffentliche Adresse). Im Heimnetz ist das unnötig und eine häufige Ursache für einseitigen Ton: STUN und ICE im "
                    "Softphone ausschalten.")

    # --- Codec ----------------------------------------------------------------------------------------------------------------
    namen = []
    for a in anrufe.values():
        angenommen = [e for e in (a["server_sdp"] if a["richtung"] == "aus" else a["unsere_sdp"]) if e["code"] == 200]
        for e in angenommen:
            if e["pts"]:
                pt = e["pts"][0]
                namen.append(CODECS.get(pt) or e["maps"].get(pt) or ("Nutzlasttyp " + pt))
    if namen:
        ausgabe("INFO", "Vereinbarter Codec: %s." % ", ".join(sorted(set(namen))))

    # --- Ton je Richtung -------------------------------------------------------------------------------------------------------------
    if own_ports and srv_ports:
        aus = [r for r in rtp if r[2] in own_ports and r[4] in srv_ports]
        ein = [r for r in rtp if r[2] in srv_ports and r[4] in own_ports]
        quelle = "nach den Ports aus dem SDP"
    else:
        aus = [r for r in rtp if r[1] == eigen]
        ein = [r for r in rtp if r[3] == eigen]
        quelle = "ohne Port-Angaben aus dem SDP (der Anruf lief wohl schon vor der Aufnahme), alle übrigen UDP-Pakete"
    zeiten = [r[0] for r in aus + ein]
    spanne = (max(zeiten) - min(zeiten)) if zeiten else 0.0
    n_aus, n_ein = len(aus), len(ein)
    hoch, tief = max(n_aus, n_ein), min(n_aus, n_ein)
    audio_problem = None   # "aus" (Rechner sendet nichts) oder "ein"
    if hoch == 0:
        if any(a["codes"] and 200 in a["codes"] for a in anrufe.values()):
            ausgabe("FEHLER", "Der Anruf wurde angenommen, aber es wurde kein Ton in keiner Richtung aufgezeichnet (%s). Der Ton läuft vielleicht über "
                    "eine andere Schnittstelle oder ein anderes Protokoll, oder der Anruf ist sofort wieder beendet worden." % quelle)
    elif hoch < 50:
        ausgabe("INFO", "Zu wenig Ton für ein Urteil: %d Pakete zum Server und %d vom Server in %.0f Sekunden (ein Gespräch von wenigen Sekunden). Bitte "
                "mindestens 10 Sekunden sprechen." % (n_aus, n_ein, spanne))
    elif tief < max(5, 0.05 * hoch):
        richtung_fehlt = "zum Server" if n_aus < n_ein else "vom Server"
        ausgabe("FEHLER", "Der Ton fließt nur in eine Richtung: %d Pakete zum Server und %d vom Server in %.0f Sekunden. Es fehlt der Ton %s."
                % (n_aus, n_ein, spanne, richtung_fehlt))
        audio_problem = "aus" if n_aus < n_ein else "ein"
    elif tief / hoch < 0.7:
        ausgabe("WARNUNG", "Der Ton fließt in beide Richtungen, aber ungleich: %d Pakete zum Server und %d vom Server in %.0f Sekunden. Das deutet auf "
                "Paketverlust oder Aussetzer (WLAN, Auslastung)." % (n_aus, n_ein, spanne))
    else:
        ausgabe("OK", "Der Ton fließt in beide Richtungen: %d Pakete zum Server und %d vom Server in %.0f Sekunden." % (n_aus, n_ein, spanne))

    # --- Audioströme des Programms ---------------------------------------------------------------------------------------------------
    laufend = []
    if top is None:
        if audio_problem == "aus":
            ausgabe("INFO", "Die Audioströme (PipeWire) konnten während des Anrufs nicht mitgemessen werden. Die Prüfung „Ton“ während eines Anrufs "
                    "ausführen, um zu sehen, ob das Programm Daten liefert.")
    else:
        laufend = [(n, e) for n, e in top.items() if e["laeuft"] >= 3]
        if laufend:
            ausgabe("INFO", "Programme mit laufendem Audiostrom: %s." % ", ".join("„%s“" % n for n, _ in laufend))
            fehler = [(n, e["err"]) for n, e in laufend if e["err"] > 0]
            if fehler:
                ausgabe("WARNUNG", "Der Audiostrom von %s meldet Fehler (Aussetzer in der Tonverarbeitung, ERR in pw-top)." %
                        ", ".join("„%s“ (%d)" % x for x in fehler))
        else:
            ausgabe("INFO" if audio_problem is None else "WARNUNG",
                    "Während der Aufnahme lief kein Programm mit Audiostrom (pw-top: nichts mit Daten)." +
                    (" Das passt zum fehlenden Ton zum Server." if audio_problem == "aus" else ""))

    # --- Urteil -------------------------------------------------------------------------------------------------------------------------
    if audio_problem == "aus":
        if top is not None and not laufend:
            ausgabe("FEHLER", "Wahrscheinliche Ursache: Das Softphone liefert keinen Ton, obwohl es angemeldet ist (nur angemeldete, aber stille Audioströme). "
                    "Unter PipeWire hilft meist, das Programm mit der Umgebungsvariablen PULSE_LATENCY_MSEC=30 zu starten (zum Beispiel im Starter und im "
                    "Autostart-Eintrag); danach neu telefonieren. Außerdem die Prüfung „Ton“ ausführen (Standardgeräte, stumm geschaltet).")
        else:
            ausgabe("FEHLER", "Wahrscheinliche Ursache: Vom Rechner geht kaum Ton zum Router. Das Programm liefert ihn nicht (Mikrofon stumm oder falsches Gerät "
                    "im Softphone, oder Audio unter PipeWire: Programm mit PULSE_LATENCY_MSEC=30 starten). Die Prüfung „Ton“ nennt Standardgeräte und Lautstärke.")
    elif audio_problem == "ein":
        ausgabe("FEHLER", "Wahrscheinliche Ursache: Vom Router kommt kaum Ton an. Prüfen: wirklich eingeschaltete Firewall (Prüfung „Internettelefonie“), die "
                "Ton-Adresse im SDP (siehe oben, Docker/VPN), STUN/ICE im Softphone ausschalten, in der Fritz!Box die Einstellungen des IP-Telefons.")


if __name__ == "__main__":
    main()
