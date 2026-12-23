using System.Diagnostics;
using System.Text.Json;
using Diagnostiker.Kern;

namespace Diagnostiker.Tests;

/// <summary>Prüft module/system/audio.sh und audio-pipewire.py mit nachgebauter Ausgabe von pw-dump, pw-top, pactl und amixer.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class AudioModulTests : IDisposable
{
    readonly string _ordner = Directory.CreateTempSubdirectory("audiotest").FullName;
    string Bin => Path.Combine(_ordner, "bin");
    string Werkzeuge => Path.Combine(_ordner, "werk");
    string Proc => Path.Combine(_ordner, "proc");
    readonly List<object> _objekte = new();
    string _top = "";

    public AudioModulTests()
    {
        Directory.CreateDirectory(Bin); Directory.CreateDirectory(Werkzeuge); Directory.CreateDirectory(Proc);
        // Nur die gebrauchten Standardwerkzeuge, damit ein auf dem Entwicklungsrechner vorhandenes pw-dump oder pactl die Tests nicht beeinflusst.
        foreach (var n in new[] { "sh", "mktemp", "dirname", "timeout", "grep", "sed", "awk", "cat", "rm", "mkdir", "python3", "head", "read", "tr" })
            foreach (var d in new[] { "/usr/bin", "/bin" })
                if (File.Exists(Path.Combine(d, n))) { File.CreateSymbolicLink(Path.Combine(Werkzeuge, n), Path.Combine(d, n)); break; }
    }

    public void Dispose() => Directory.Delete(_ordner, true);

    // ---- Bausteine für die nachgebaute pw-dump-Ausgabe ------------------------------------------------------------------
    static object Props(double volume = 1.0, double[]? kanaele = null, bool stumm = false) =>
        new { volume, mute = stumm, softMute = false, channelVolumes = kanaele ?? new[] { 0.729 } };   // 0,729 = 90 % auf der kubischen Skala

    void Geraet(int id, string beschreibung, string profil = "pro-audio") => _objekte.Add(new
    {
        id, type = "PipeWire:Interface:Device",
        info = new { props = new Dictionary<string, object> { ["media.class"] = "Audio/Device", ["device.description"] = beschreibung },
                     @params = new { Profile = new[] { new { name = profil } } } }
    });

    void Knoten(int id, string klasse, string name, string beschreibung, string zustand = "suspended", object? props = null, string? programm = null)
    {
        var p = new Dictionary<string, object> { ["media.class"] = klasse, ["node.name"] = name, ["node.description"] = beschreibung };
        if (programm != null) p["application.name"] = programm;
        _objekte.Add(new { id, type = "PipeWire:Interface:Node", info = new { state = zustand, props = p, @params = new { Props = new[] { props ?? Props() } } } });
    }

    void Senke(int id, string name, string beschreibung, object? props = null) => Knoten(id, "Audio/Sink", name, beschreibung, "running", props);
    void Quelle(int id, string name, string beschreibung, object? props = null) => Knoten(id, "Audio/Source", name, beschreibung, "suspended", props);
    void Standard(string? senke, string? quelle) => _objekte.Add(new
    {
        id = 41, type = "PipeWire:Interface:Metadata", props = new { metadata_name = "default" },
        metadata = new object[]
        {
            new { key = "default.audio.sink", value = new { name = senke } },
            new { key = "default.audio.source", value = new { name = quelle } }
        }
    });
    void Strom(int id, string programm, string zustand = "running", bool verbinden = true, int senke = 10, bool aufnahme = false, object? props = null)
    {
        Knoten(id, aufnahme ? "Stream/Input/Audio" : "Stream/Output/Audio", programm, programm, zustand, props, programm);
        if (verbinden) _objekte.Add(new { id = 100 + id, type = "PipeWire:Interface:Link", info = new { outputnodeid = id, inputnodeid = senke } });
    }

    void Top(int id, string status, int quant, int rate, int err = 0, string name = "Phone") =>
        _top += $"{status}   {id,3} {quant,6} {rate,6}   9,7us  11,8us  0,00  0,00 {err,4}    S16LE 2 48000 {name}\n";

    void Gesund()
    {
        Geraet(5, "Headset");
        Senke(10, "alsa_output.usb-headset.analog-stereo", "Headset Analoges Stereo");
        Quelle(11, "alsa_input.usb-headset.mono", "Headset Mono");
        Standard("alsa_output.usb-headset.analog-stereo", "alsa_input.usb-headset.mono");
    }

    string Lauf(string werkzeuge = "pw")
    {
        // JSON-Schlüssel mit Bindestrich lassen sich in C# nicht als Eigenschaftsnamen schreiben: nachträglich ersetzen.
        var json = JsonSerializer.Serialize(_objekte)
            .Replace("\"metadata_name\"", "\"metadata.name\"")
            .Replace("\"outputnodeid\"", "\"output-node-id\"").Replace("\"inputnodeid\"", "\"input-node-id\"");
        File.WriteAllText(Path.Combine(_ordner, "dump.json"), json);
        File.WriteAllText(Path.Combine(_ordner, "top.txt"), "S   ID  QUANT   RATE    WAIT    BUSY   W/Q   B/Q  ERR FORMAT           NAME \n" + _top);
        if (werkzeuge == "pw")
        {
            Attrappe("pw-dump", $"cat '{_ordner}/dump.json'");
            Attrappe("pw-top", $"cat '{_ordner}/top.txt'");
        }
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "system", "audio.sh"));
        psi.Environment["PATH"] = Bin + ":" + Werkzeuge;
        psi.Environment["DIAGNOSTIKER_PROC"] = Proc;
        using var p = Process.Start(psi)!;
        var aus = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return aus;
    }

    void Attrappe(string name, string inhalt)
    {
        var p = Path.Combine(Bin, name);
        File.WriteAllText(p, "#!/bin/sh\n" + inhalt + "\n");
        File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    static Status Bewerten(string aus)
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var s = module.Single(m => m.Id == "system.audio").Schritte.Single(x => x.Os == "linux");
        var res = new SchrittErgebnis { Ausgabe = aus, ExitCode = 0 };
        ModulAusfuehrer.Bewerten(s, res);
        return res.Status;
    }

    // ---- PipeWire ------------------------------------------------------------------------------------------------------
    [Fact]
    public void Gesundes_System_mit_laufendem_Programm_ist_in_Ordnung()
    {
        Gesund(); Strom(20, "Phone"); Top(20, "R", 4800, 48000);
        var aus = Lauf();
        Assert.Contains("[OK] Standard-Ausgabe: Headset Analoges Stereo, Lautstärke 90 %.", aus);
        Assert.Contains("[OK] Standard-Aufnahme: Headset Mono, Pegel 90 %.", aus);
        Assert.Contains("[OK] Programm „Phone“ (Wiedergabe): läuft, Daten fließen.", aus);
        Assert.Contains("pactl", aus);   // Hinweis, dass pactl fehlt
        Assert.Equal(Status.Ok, Bewerten(aus));
    }

    [Fact]
    public void Angemeldeter_aber_stummer_Strom_ist_ein_Fehler_mit_Hinweis_auf_die_Puffervorgabe()
    {
        Gesund(); Strom(20, "Phone"); Top(20, "R", 0, 0);
        var aus = Lauf();
        Assert.Contains("[FEHLER] Programm „Phone“ (Wiedergabe): als laufend angemeldet, aber es fließen keine Daten", aus);
        Assert.Contains("PULSE_LATENCY_MSEC=30", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Leerlaufender_Strom_ist_nur_eine_Information()
    {
        Gesund(); Strom(20, "Musik", "idle", verbinden: false);
        var aus = Lauf();
        Assert.Contains("[INFO] Programm „Musik“ (Wiedergabe): angemeldet, aber gerade ohne Ton (Zustand idle).", aus);
        Assert.Equal(Status.Ok, Bewerten(aus));   // die Standardgeräte sind in Ordnung, der Leerlauf ist nur eine Information
    }

    [Fact]
    public void Aussetzer_und_fehlende_Verbindung_sind_Warnungen()
    {
        Gesund(); Strom(20, "Phone"); Top(20, "R", 4800, 48000, err: 7);
        Strom(21, "Musik", verbinden: false); Top(21, "R", 4800, 48000, name: "Musik");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Programm „Phone“ (Wiedergabe): Daten fließen, aber 7 Aussetzer", aus);
        Assert.Contains("[WARNUNG] Programm „Musik“ (Wiedergabe): meldet sich als laufend, ist aber mit keinem Gerät verbunden.", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Stumme_und_auf_null_gestellte_Standardgeraete_werden_gemeldet()
    {
        Geraet(5, "Headset");
        Senke(10, "ausgang", "Lautsprecher", Props(stumm: true));
        Quelle(11, "eingang", "Mikrofon", Props(kanaele: new[] { 0.0 }));
        Standard("ausgang", "eingang");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Standard-Ausgabe: Lautsprecher, Lautstärke 90 %: stumm geschaltet.", aus);
        Assert.Contains("[WARNUNG] Standard-Aufnahme: Mikrofon, Pegel 0 %: Pegel steht auf 0.", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void HDMI_als_Standard_obwohl_ein_anderer_Ausgang_da_ist_wird_gewarnt()
    {
        Geraet(5, "Intern");
        Senke(10, "alsa_output.pci.hdmi-stereo", "HDMI / DisplayPort");
        Senke(12, "alsa_output.pci.analog-stereo", "Lautsprecher");
        Standard("alsa_output.pci.hdmi-stereo", null);
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Die Standard-Ausgabe ist ein Bildschirmanschluss (HDMI/DisplayPort), obwohl „Lautsprecher“ vorhanden ist.", aus);
    }

    [Fact]
    public void HDMI_als_einziger_Ausgang_ist_keine_Warnung()
    {
        Geraet(5, "Intern");
        Senke(10, "alsa_output.pci.hdmi-stereo", "HDMI / DisplayPort");
        Standard("alsa_output.pci.hdmi-stereo", null);
        Assert.DoesNotContain("Bildschirmanschluss", Lauf());
    }

    [Fact]
    public void Ohne_Ausgabegeraet_ist_es_ein_Fehler_ein_ausgeschaltetes_Geraet_nur_eine_Information()
    {
        Geraet(5, "Internes Audio", "off");
        var aus = Lauf();
        Assert.Contains("[INFO] Audiogerät „Internes Audio“ ist ausgeschaltet", aus);
        Assert.Contains("[FEHLER] Kein Ausgabegerät", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Aufnahmestrom_wird_als_Aufnahme_bezeichnet()
    {
        Gesund(); Strom(20, "Phone", aufnahme: true); Top(20, "R", 4800, 48000);
        Assert.Contains("Programm „Phone“ (Aufnahme): läuft", Lauf());
    }

    // ---- Andere Audioserver ----------------------------------------------------------------------------------------------
    [Fact]
    public void PulseAudio_wird_ueber_pactl_geprueft()
    {
        Attrappe("pactl", "case \"$1\" in info) printf 'Server Name: pulseaudio\\nDefault Sink: s1\\nDefault Source: q1\\n';; get-sink-mute) echo 'Mute: yes';; get-sink-volume) echo 'Volume: front-left: 40000 /  61% / -13 dB';; get-source-mute) echo 'Mute: no';; esac");
        var aus = Lauf("keine");
        Assert.Contains("[INFO] Audioserver: pulseaudio.", aus);
        Assert.Contains("[WARNUNG] Standard-Ausgabe s1: stumm geschaltet.", aus);
        Assert.Contains("[OK] Standard-Aufnahme q1.", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Ohne_Audioserver_werden_die_ALSA_Regler_gelesen()
    {
        Directory.CreateDirectory(Path.Combine(Proc, "asound"));
        File.WriteAllText(Path.Combine(Proc, "asound/cards"), " 0 [PCH            ]: HDA-Intel - HDA Intel PCH\n                      HDA Intel PCH at 0xf7e10000 irq 33\n");
        Attrappe("amixer",
            "cat <<'X'\n" +
            "Simple mixer control 'Master',0\n  Capabilities: pvolume pswitch\n  Front Left: Playback 40 [62%] [off]\n" +
            "Simple mixer control 'Headphone',0\n  Capabilities: pvolume pswitch\n  Front Left: Playback 0 [0%] [off]\n" +
            "Simple mixer control 'PCM',0\n  Capabilities: pvolume\n  Front Left: Playback 200 [78%] [on]\n" +
            "Simple mixer control 'Mic',0\n  Capabilities: cvolume cswitch\n  Front Left: Capture 0 [0%] [off]\n" +
            "X");
        var aus = Lauf("keine");
        Assert.Contains("[INFO] Soundkarte 0: HDA-Intel - HDA Intel PCH", aus);
        Assert.Contains("[WARNUNG] Karte 0: Regler Master ist stumm geschaltet.", aus);
        Assert.Contains("[INFO] Karte 0: Regler Headphone ist aus", aus);
        Assert.Contains("[OK] Karte 0: Regler PCM an (78 %).", aus);
        Assert.Contains("[WARNUNG] Karte 0: Aufnahme-Regler Mic ist stumm geschaltet", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Ohne_Soundkarte_ist_es_ein_Fehler()
    {
        var aus = Lauf("keine");
        Assert.Contains("[FEHLER] Keine Soundkarte gefunden", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Nicht_erreichbares_PipeWire_wird_gemeldet_und_faellt_auf_ALSA_zurueck()
    {
        Attrappe("pw-dump", "exit 1");
        var aus = Lauf("eigene");
        Assert.Contains("[WARNUNG] PipeWire ist installiert, aber nicht erreichbar", aus);
        Assert.Contains("[FEHLER] Keine Soundkarte gefunden", aus);
    }
}
