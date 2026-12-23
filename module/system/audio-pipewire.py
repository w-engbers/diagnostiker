#!/usr/bin/env python3
"""Auswertung des Audioservers PipeWire für das Modul system.audio (nur lesend).

Aufruf: audio-pipewire.py <pw-dump.json> [<pw-top.txt>]
Eingabe: die Ausgabe von `pw-dump` (JSON) und optional die letzte Messung von `pw-top -b` (mit LC_ALL=C).
Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER], die die Regeln des Manifests auswerten.
Nur Standardbibliothek.
"""
import json
import re
import sys


def ausgabe(marke, text):
    print(f"[{marke}] {text}")


def eigenschaften(objekt):
    return objekt.get("info", {}).get("props", {})


def props_param(objekt):
    liste = objekt.get("info", {}).get("params", {}).get("Props") or []
    return liste[0] if liste else {}


def lautstaerke_und_stumm(objekt):
    """Lautstärke in Prozent (wie in wpctl: kubische Skala) und Stummschaltung eines Knotens."""
    p = props_param(objekt)
    stumm = bool(p.get("mute")) or bool(p.get("softMute"))
    kanaele = p.get("channelVolumes") or []
    if not kanaele:
        return None, stumm
    linear = max(kanaele) * float(p.get("volume", 1.0))
    return round(max(linear, 0.0) ** (1.0 / 3.0) * 100), stumm


def top_lesen(pfad):
    """pw-top -b: {Knoten-ID: dict} aus dem letzten Block (Spalten S ID QUANT RATE WAIT BUSY W/Q B/Q ERR FORMAT NAME)."""
    ergebnis = {}
    if not pfad:
        return ergebnis
    try:
        zeilen = open(pfad, encoding="utf-8", errors="replace").read().splitlines()
    except OSError:
        return ergebnis
    for z in zeilen:
        t = z.split()
        if len(t) < 9 or t[0] == "S" or not t[1].isdigit():
            continue
        if not t[2].isdigit() or not t[3].isdigit() or not t[8].isdigit():
            continue
        ergebnis[int(t[1])] = {"status": t[0], "quant": int(t[2]), "rate": int(t[3]), "err": int(t[8])}
    return ergebnis


def standardgeraet(metadaten, schluessel):
    for m in metadaten:
        for eintrag in m.get("metadata", []):
            if eintrag.get("key") == schluessel:
                wert = eintrag.get("value")
                if isinstance(wert, dict):
                    return wert.get("name")
    return None


def ist_hdmi(knoten):
    p = eigenschaften(knoten)
    text = " ".join(str(p.get(k, "")) for k in ("node.name", "node.description", "device.profile.name", "api.alsa.pcm.id")).lower()
    return "hdmi" in text or "displayport" in text or "hdmi/dp" in text


def beschreibung(knoten):
    p = eigenschaften(knoten)
    return p.get("node.description") or p.get("node.nick") or p.get("node.name") or f"Knoten {knoten['id']}"


def programmname(knoten):
    p = eigenschaften(knoten)
    return p.get("application.name") or p.get("node.description") or p.get("node.name") or f"Strom {knoten['id']}"


def main():
    if len(sys.argv) < 2:
        print("Aufruf: audio-pipewire.py <pw-dump.json> [<pw-top.txt>]", file=sys.stderr)
        return 2
    try:
        objekte = json.load(open(sys.argv[1], encoding="utf-8"))
    except (OSError, ValueError):
        ausgabe("FEHLER", "Die Ausgabe von pw-dump ließ sich nicht lesen.")
        return 0
    top = top_lesen(sys.argv[2] if len(sys.argv) > 2 else None)

    knoten = [o for o in objekte if str(o.get("type", "")).endswith(":Node")]
    geraete = [o for o in objekte if str(o.get("type", "")).endswith(":Device")]
    links = [o for o in objekte if str(o.get("type", "")).endswith(":Link")]
    metadaten = [o for o in objekte if str(o.get("type", "")).endswith(":Metadata") and o.get("props", {}).get("metadata.name") == "default"]

    klasse = lambda o: eigenschaften(o).get("media.class", "")
    senken = [k for k in knoten if klasse(k) == "Audio/Sink"]
    quellen = [k for k in knoten if klasse(k) == "Audio/Source"]
    quellen_mit_mikrofon = [k for k in quellen if not eigenschaften(k).get("node.name", "").endswith(".monitor")]
    stroeme = [k for k in knoten if klasse(k) in ("Stream/Output/Audio", "Stream/Input/Audio")]

    # ---- Geräte ----------------------------------------------------------------------------------------------------
    karten = [g for g in geraete if eigenschaften(g).get("media.class") == "Audio/Device"]
    if not karten and not senken:
        ausgabe("FEHLER", "Der Audioserver kennt keine Audiogeräte: Treiber oder Firmware fehlt, das Gerät ist abgeschaltet oder defekt.")
    for g in karten:
        profil = (g.get("info", {}).get("params", {}).get("Profile") or [{}])[0]
        if profil.get("name") == "off":
            ausgabe("INFO", f"Audiogerät „{eigenschaften(g).get('device.description', 'unbekannt')}“ ist ausgeschaltet (Profil „Aus“). "
                            "Bei einem Gerät, das gebraucht wird, in den Toneinstellungen ein Profil wählen.")
    if not senken:
        ausgabe("FEHLER", "Kein Ausgabegerät (Lautsprecher, Kopfhörer) vorhanden: Es kann kein Ton ausgegeben werden.")
    if not quellen_mit_mikrofon:
        ausgabe("INFO", "Kein Aufnahmegerät (Mikrofon) vorhanden.")

    # ---- Standardgeräte ----------------------------------------------------------------------------------------------
    name_senke = standardgeraet(metadaten, "default.audio.sink")
    name_quelle = standardgeraet(metadaten, "default.audio.source")
    senke = next((k for k in senken if eigenschaften(k).get("node.name") == name_senke), None)
    quelle = next((k for k in quellen_mit_mikrofon if eigenschaften(k).get("node.name") == name_quelle), None)

    if senken and senke is None:
        ausgabe("WARNUNG", "Es ist kein Standard-Ausgabegerät festgelegt: Programme finden womöglich keinen Ausgang.")
    if senke is not None:
        prozent, stumm = lautstaerke_und_stumm(senke)
        text = f"Standard-Ausgabe: {beschreibung(senke)}" + (f", Lautstärke {prozent} %" if prozent is not None else "")
        if stumm:
            ausgabe("WARNUNG", f"{text}: stumm geschaltet.")
        elif prozent == 0:
            ausgabe("WARNUNG", f"{text}: Lautstärke steht auf 0.")
        else:
            ausgabe("OK", text + ".")
        if ist_hdmi(senke):
            andere = [k for k in senken if k is not senke and not ist_hdmi(k)]
            if andere:
                ausgabe("WARNUNG", f"Die Standard-Ausgabe ist ein Bildschirmanschluss (HDMI/DisplayPort), obwohl „{beschreibung(andere[0])}“ vorhanden ist. "
                                   "Ist am Bildschirm kein Lautsprecher, hört man nichts: In den Toneinstellungen das richtige Ausgabegerät wählen.")
    if quelle is not None:
        prozent, stumm = lautstaerke_und_stumm(quelle)
        text = f"Standard-Aufnahme: {beschreibung(quelle)}" + (f", Pegel {prozent} %" if prozent is not None else "")
        if stumm:
            ausgabe("WARNUNG", f"{text}: stumm geschaltet (Mikrofon aus).")
        elif prozent == 0:
            ausgabe("WARNUNG", f"{text}: Pegel steht auf 0.")
        else:
            ausgabe("OK", text + ".")
    elif quellen_mit_mikrofon:
        ausgabe("WARNUNG", "Es ist kein Standard-Aufnahmegerät festgelegt: Programme finden womöglich kein Mikrofon.")

    # ---- Programme (Ströme) ------------------------------------------------------------------------------------------
    verbunden = {}
    for l in links:
        i = l.get("info", {})
        verbunden.setdefault(i.get("output-node-id"), []).append(i.get("input-node-id"))
        verbunden.setdefault(i.get("input-node-id"), []).append(i.get("output-node-id"))

    if not stroeme:
        ausgabe("INFO", "Zurzeit spielt oder nimmt kein Programm Ton auf. Ein Programm, das Ton ausgeben soll, jetzt starten und den Test wiederholen.")
    for s in stroeme:
        art = "Wiedergabe" if klasse(s) == "Stream/Output/Audio" else "Aufnahme"
        name = programmname(s)
        zustand = s.get("info", {}).get("state", "")
        messung = top.get(s["id"])
        _, stumm = lautstaerke_und_stumm(s)
        if stumm:
            ausgabe("WARNUNG", f"Programm „{name}“ ({art}): in der Lautstärkeregelung stumm geschaltet.")
        if zustand == "running":
            fliesst = messung is None or (messung["status"] in ("R", "T", "t") and messung["quant"] > 0 and messung["rate"] > 0)
            if not verbunden.get(s["id"]):
                ausgabe("WARNUNG", f"Programm „{name}“ ({art}): meldet sich als laufend, ist aber mit keinem Gerät verbunden.")
            elif not fliesst:
                ausgabe("FEHLER", f"Programm „{name}“ ({art}): als laufend angemeldet, aber es fließen keine Daten (Puffergröße {messung['quant']}, Status {messung['status']}). "
                                  "Typisch für Programme, die über die Pulse-Schnittstelle von PipeWire arbeiten und keine Puffervorgabe machen: "
                                  "das Programm mit PULSE_LATENCY_MSEC=30 starten (zum Beispiel PULSE_LATENCY_MSEC=30 programmname).")
            elif messung is not None and messung["err"] > 0:
                ausgabe("WARNUNG", f"Programm „{name}“ ({art}): Daten fließen, aber {messung['err']} Aussetzer seit dem Start des Stroms (knackt oder ruckelt der Ton?).")
            else:
                ausgabe("OK", f"Programm „{name}“ ({art}): läuft, Daten fließen.")
        else:
            ausgabe("INFO", f"Programm „{name}“ ({art}): angemeldet, aber gerade ohne Ton (Zustand {zustand or 'unbekannt'}).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
