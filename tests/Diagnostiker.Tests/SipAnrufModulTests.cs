using System.Diagnostics;
using System.Text;
using Diagnostiker.Kern;

namespace Diagnostiker.Tests;

/// <summary>
/// Prüft module/netz/sip-anruf.sh und sip-anruf-auswertung.py. Die Aufnahmen sind künstlich gebaute pcap-Dateien, die das ECHTE tcpdump (-r, ohne Root)
/// einliest, damit das Ausgabeformat nicht nachgebaut ist. Nur das Aufnehmen (-w) und die Werkzeuge ip, getent, id, pw-top, runuser sind Attrappen.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class SipAnrufModulTests : IDisposable
{
    const string Router = "192.0.2.1", Eigen = "192.0.2.50", TcpdumpEcht = "/usr/bin/tcpdump";
    readonly string _ordner = Directory.CreateTempSubdirectory("sipanruf").FullName;
    string Bin => Path.Combine(_ordner, "bin");
    string Werkzeuge => Path.Combine(_ordner, "werk");
    string Zwischen => Path.Combine(_ordner, "tmp");

    readonly List<byte[]> _sip = new();
    readonly List<byte[]> _rtp = new();
    string _pwtop = "";
    string _root = "0";
    bool _aufnahmeFehlt;
    bool _ohneTcpdump;
    string _sudoUser = "werne";

    public SipAnrufModulTests()
    {
        foreach (var d in new[] { Bin, Werkzeuge, Zwischen })
            Directory.CreateDirectory(d);
        foreach (var n in new[] { "sh", "awk", "sed", "head", "cat", "mktemp", "mkdir", "chmod", "rm", "timeout", "python3", "env", "dirname", "cp" })
            foreach (var d in new[] { "/usr/bin", "/bin" })
                if (File.Exists(Path.Combine(d, n))) { File.CreateSymbolicLink(Path.Combine(Werkzeuge, n), Path.Combine(d, n)); break; }
    }

    public void Dispose() => Directory.Delete(_ordner, true);

    // ---------- pcap bauen ----------
    static byte[] Udp(double t, string src, int sport, string dst, int dport, byte[] nutzlast)
    {
        var udp = new byte[8 + nutzlast.Length];
        udp[0] = (byte)(sport >> 8); udp[1] = (byte)sport; udp[2] = (byte)(dport >> 8); udp[3] = (byte)dport;
        udp[4] = (byte)((8 + nutzlast.Length) >> 8); udp[5] = (byte)(8 + nutzlast.Length);
        nutzlast.CopyTo(udp, 8);
        var ip = new byte[20];
        ip[0] = 0x45; ip[2] = (byte)((20 + udp.Length) >> 8); ip[3] = (byte)(20 + udp.Length); ip[8] = 64; ip[9] = 17;
        System.Net.IPAddress.Parse(src).GetAddressBytes().CopyTo(ip, 12);
        System.Net.IPAddress.Parse(dst).GetAddressBytes().CopyTo(ip, 16);
        var eth = new byte[] { 2, 0, 0, 0, 0, 1, 2, 0, 0, 0, 0, 2, 8, 0 };
        var rahmen = eth.Concat(ip).Concat(udp).ToArray();
        var kopf = new byte[16];
        BitConverter.GetBytes((uint)t).CopyTo(kopf, 0);
        BitConverter.GetBytes((uint)((t - Math.Floor(t)) * 1e6)).CopyTo(kopf, 4);
        BitConverter.GetBytes((uint)rahmen.Length).CopyTo(kopf, 8);
        BitConverter.GetBytes((uint)rahmen.Length).CopyTo(kopf, 12);
        return kopf.Concat(rahmen).ToArray();
    }

    static byte[] Pcap(IEnumerable<byte[]> pakete, int snap)
    {
        var global = new byte[24];
        BitConverter.GetBytes(0xa1b2c3d4).CopyTo(global, 0);
        global[4] = 2; global[6] = 4;
        BitConverter.GetBytes(snap).CopyTo(global, 16);
        global[20] = 1;
        return global.Concat(pakete.SelectMany(p => p)).ToArray();
    }

    static string Sdp(string ip, int port, string pts = "9 0 101") =>
        $"v=0\r\no=- 1 1 IN IP4 {ip}\r\ns=-\r\nc=IN IP4 {ip}\r\nt=0 0\r\nm=audio {port} RTP/AVP {pts}\r\na=rtpmap:9 G722/8000\r\na=rtpmap:101 telephone-event/8000\r\n";

    static byte[] SipText(string start, string cseq, string body = "", string callId = "abc123@192.0.2.50") =>
        Encoding.ASCII.GetBytes($"{start}\r\nVia: SIP/2.0/UDP {Eigen}:5060;branch=z9hG4bK1\r\nFrom: <sip:alice@example.invalid>;tag=1\r\n" +
                                $"To: <sip:**610@example.invalid>\r\nCall-ID: {callId}\r\nCSeq: {cseq}\r\nContent-Length: {body.Length}\r\n\r\n{body}");

    void Zum(double t, string start, string cseq, string body = "", string callId = "abc123@192.0.2.50") =>
        _sip.Add(Udp(t, Eigen, 5060, Router, 5060, SipText(start, cseq, body, callId)));

    void Vom(double t, string start, string cseq, string body = "", string callId = "abc123@192.0.2.50") =>
        _sip.Add(Udp(t, Router, 5060, Eigen, 5060, SipText(start, cseq, body, callId)));

    /// <summary>Ausgehender Anruf, angenommen, mit Ton in beide Richtungen (Anzahl je Richtung einstellbar).</summary>
    void Anruf(int aus = 600, int ein = 600, string tonAdresse = Eigen)
    {
        Zum(1700000001, "INVITE sip:**610@192.0.2.1 SIP/2.0", "1 INVITE", Sdp(tonAdresse, 40000));
        Vom(1700000001.1, "SIP/2.0 100 Trying", "1 INVITE");
        Vom(1700000002, "SIP/2.0 200 OK", "1 INVITE", Sdp(Router, 7078));
        Zum(1700000002.1, "ACK sip:**610@192.0.2.1 SIP/2.0", "1 ACK");
        Ton(aus, ein);
        Zum(1700000020, "BYE sip:**610@192.0.2.1 SIP/2.0", "2 BYE");
    }

    void Ton(int aus, int ein)
    {
        for (var i = 0; i < aus; i++) _rtp.Add(Udp(1700000003 + i * 0.02, Eigen, 40000, Router, 7078, new byte[] { 0x80, 0x09 }.Concat(new byte[40]).ToArray()));
        for (var i = 0; i < ein; i++) _rtp.Add(Udp(1700000003.01 + i * 0.02, Router, 7078, Eigen, 40000, new byte[] { 0x80, 0x09 }.Concat(new byte[40]).ToArray()));
    }

    static string Top(params (string stat, int quant, int err, string name)[] strome)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < 5; i++)
        {
            sb.AppendLine("S   ID  QUANT   RATE    WAIT    BUSY   W/Q   B/Q  ERR FORMAT           NAME ");
            sb.AppendLine("S   30      0      0    ---     ---   ---   ---     0                  Dummy-Driver");
            sb.AppendLine("R   38   2048  48000   7,7us  20,8us  0,00  0,00    0    S16LE 2 48000 alsa_output.usb-Headset-00.analog-stereo");
            foreach (var s in strome)
                sb.AppendLine($"{s.stat}   83 {s.quant,6}  48000  42,0us  15,0us  0,00  0,00 {s.err,4}    S16LE 2 48000  = {s.name}");
        }
        return sb.ToString();
    }

    // ---------- Lauf ----------
    static void Attrappe(string bin, string name, string inhalt)
    {
        var p = Path.Combine(bin, name);
        File.WriteAllText(p, "#!/bin/sh\n" + inhalt + "\n");
        File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    string Lauf(string server = "fritz.box", string dauer = "1", string bereit = "ja")
    {
        Assert.True(File.Exists(TcpdumpEcht), "Für diese Tests muss tcpdump installiert sein (es liest die künstlichen Aufnahmen).");
        File.WriteAllBytes(Path.Combine(_ordner, "sip.pcap"), Pcap(_sip, 65535));
        File.WriteAllBytes(Path.Combine(_ordner, "rtp.pcap"), Pcap(_rtp.OrderBy(b => BitConverter.ToUInt32(b, 0) * 1e6 + BitConverter.ToUInt32(b, 4)), 56));
        File.WriteAllText(Path.Combine(_ordner, "pwtop.txt"), _pwtop);
        Attrappe(Bin, "id", $"case \"$1\" in -nu) echo werne;; -u) if [ -n \"$2\" ]; then echo 1000; else echo {_root}; fi;; *) echo uid;; esac");
        Attrappe(Bin, "getent", $"echo '{Router} STREAM fritz.box'");
        Attrappe(Bin, "ip",
            "case \"$1\" in route) echo '" + Router + " dev eno1 src " + Eigen + " uid 0';; " +
            "*) echo '2: eno1    inet " + Eigen + "/24 brd 192.0.2.255 scope global eno1\\       valid_lft forever'; " +
            "echo '3: docker0    inet 172.17.0.1/16 brd 172.17.255.255 scope global docker0\\       valid_lft forever';; esac");
        Attrappe(Bin, "pw-top", $"cat '{_ordner}/pwtop.txt'");
        Attrappe(Bin, "runuser", "while [ \"$1\" != \"--\" ]; do shift; done; shift; exec \"$@\"");
        if (_ohneTcpdump)
            File.Delete(Path.Combine(Bin, "tcpdump"));
        else
            Attrappe(Bin, "tcpdump",
                "for a in \"$@\"; do case \"$a\" in -r) exec " + TcpdumpEcht + " \"$@\";; esac; done\n" +
                (_aufnahmeFehlt ? "exit 1" :
                 "p=; s=; f=; for a in \"$@\"; do [ \"$p\" = -w ] && f=$a; [ \"$p\" = -s ] && s=$a; p=$a; done\n" +
                 $"if [ \"$s\" = 1600 ]; then cp '{_ordner}/sip.pcap' \"$f\"; else cp '{_ordner}/rtp.pcap' \"$f\"; fi"));
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "netz", "sip-anruf.sh"));
        psi.ArgumentList.Add(server);
        psi.ArgumentList.Add(dauer);
        psi.ArgumentList.Add(bereit);
        psi.Environment["PATH"] = Bin + ":" + Werkzeuge;
        psi.Environment["TMPDIR"] = Zwischen;
        psi.Environment["DIAGNOSTIKER_SIP_MINDAUER"] = "1";
        psi.Environment["SUDO_USER"] = _sudoUser;
        using var p = Process.Start(psi)!;
        var aus = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return aus;
    }

    static Status Bewerten(string aus)
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var s = module.Single(m => m.Id == "netz.sip-anruf").Schritte.Single(x => x.Os == "linux");
        var res = new SchrittErgebnis { Ausgabe = aus, ExitCode = 0 };
        ModulAusfuehrer.Bewerten(s, res);
        return res.Status;
    }

    // ---------- Tests ----------
    [Fact]
    public void Guter_Anruf_mit_Ton_in_beide_Richtungen_ist_in_Ordnung()
    {
        Anruf();
        _pwtop = Top(("R", 4800, 0, "Zoiper"));
        var aus = Lauf();
        Assert.Contains("[OK] Anruf 1 (ausgehend): vom Router beziehungsweise Gegenüber angenommen (200 OK), ACK gesehen", aus);
        Assert.Contains("[OK] Das Softphone nennt dem Router die richtige eigene Adresse", aus);
        Assert.Contains("[INFO] Vereinbarter Codec: G.722.", aus);
        Assert.Contains("[OK] Der Ton fließt in beide Richtungen: 600 Pakete zum Server und 600 vom Server", aus);
        Assert.Contains("[INFO] Programme mit laufendem Audiostrom: „Zoiper“.", aus);
        Assert.Equal(Status.Ok, Bewerten(aus));
    }

    [Fact]
    public void Bericht_enthaelt_keine_Rufnummern_Benutzernamen_oder_Call_IDs_und_der_Mitschnitt_ist_geloescht()
    {
        Anruf();
        var aus = Lauf();
        Assert.DoesNotContain("alice", aus);
        Assert.DoesNotContain("**610", aus);
        Assert.DoesNotContain("abc123", aus);
        Assert.DoesNotContain("example.invalid", aus);
        Assert.Empty(Directory.GetFileSystemEntries(Zwischen));
        Assert.Contains("[INFO] Der Mitschnitt wurde gelöscht.", aus);
    }

    [Fact]
    public void Ohne_Bestaetigung_wird_nichts_aufgenommen()
    {
        Anruf();
        var aus = Lauf(bereit: "nein");
        Assert.Contains("[INFO] Der Testanruf wurde nicht gestartet", aus);
        Assert.DoesNotContain("Aufnahme von", aus);
        Assert.Empty(Directory.GetFileSystemEntries(Zwischen));
    }

    [Fact]
    public void Ohne_Administratorrechte_oder_ohne_tcpdump_wird_nicht_aufgenommen()
    {
        _root = "1000";
        Assert.Contains("[WARNUNG] Der Mitschnitt braucht Administratorrechte", Lauf());
        _root = "0";
        _ohneTcpdump = true;
        Assert.Contains("[WARNUNG] Das Programm tcpdump fehlt", Lauf());
    }

    [Fact]
    public void Ungueltiger_Servername_wird_abgelehnt()
    {
        Assert.Contains("[FEHLER] Der Servername darf nur aus", Lauf(server: "fritz.box;rm"));
    }

    [Fact]
    public void Fehlgeschlagene_Aufnahme_wird_gemeldet()
    {
        _aufnahmeFehlt = true;
        Assert.Contains("[FEHLER] Der Mitschnitt auf der Schnittstelle eno1 ist fehlgeschlagen", Lauf());
    }

    [Fact]
    public void Fehlender_Ton_zum_Server_ohne_laufenden_Audiostrom_nennt_PULSE_LATENCY_MSEC()
    {
        Anruf(aus: 1, ein: 600);
        _pwtop = Top();
        var aus = Lauf();
        Assert.Contains("[FEHLER] Der Ton fließt nur in eine Richtung: 1 Pakete zum Server und 600 vom Server", aus);
        Assert.Contains("Es fehlt der Ton zum Server.", aus);
        Assert.Contains("kein Programm mit Audiostrom", aus);
        Assert.Contains("PULSE_LATENCY_MSEC=30", aus);
        Assert.Contains("Das Softphone liefert keinen Ton, obwohl es angemeldet ist", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Fehlender_Ton_zum_Server_mit_laufendem_Audiostrom_verweist_auf_Mikrofon_und_Gerät()
    {
        Anruf(aus: 0, ein: 600);
        _pwtop = Top(("R", 4800, 0, "Zoiper"));
        var aus = Lauf();
        Assert.Contains("[INFO] Programme mit laufendem Audiostrom: „Zoiper“.", aus);
        Assert.Contains("Mikrofon stumm oder falsches Gerät", aus);
        Assert.DoesNotContain("obwohl es angemeldet ist", aus);
    }

    [Fact]
    public void Fehlender_Ton_zum_Server_ohne_pw_top_gibt_einen_Hinweis_statt_Urteil_ueber_Audio()
    {
        Anruf(aus: 0, ein: 600);
        _sudoUser = "";
        var aus = Lauf();
        Assert.Contains("konnten während des Anrufs nicht mitgemessen werden", aus);
        Assert.Contains("[INFO] Die Audioströme wurden nicht mitgemessen", aus);
    }

    [Fact]
    public void Fehlender_Ton_vom_Server_nennt_Firewall_und_Ton_Adresse()
    {
        Anruf(aus: 600, ein: 2);
        var aus = Lauf();
        Assert.Contains("Es fehlt der Ton vom Server.", aus);
        Assert.Contains("Vom Router kommt kaum Ton an.", aus);
        Assert.Contains("STUN/ICE", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Ungleicher_Ton_ist_nur_eine_Warnung()
    {
        Anruf(aus: 600, ein: 330);
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Der Ton fließt in beide Richtungen, aber ungleich: 600 Pakete zum Server und 330 vom Server", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Ton_Adresse_einer_anderen_Schnittstelle_wird_mit_Namen_gewarnt()
    {
        Anruf(tonAdresse: "172.17.0.1");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Das Softphone nennt dem Router als Ton-Adresse die Adresse der Schnittstelle „docker0“", aus);
        Assert.DoesNotContain("172.17.0.1", aus);
    }

    [Fact]
    public void Fremde_Ton_Adresse_wird_als_STUN_ICE_gedeutet_ohne_die_Adresse_zu_nennen()
    {
        Anruf(tonAdresse: "203.0.113.9");
        var aus = Lauf();
        Assert.Contains("[INFO] Das Softphone nennt eine Ton-Adresse, die keiner Schnittstelle dieses Rechners gehört", aus);
        Assert.DoesNotContain("203.0.113.9", aus);
    }

    [Fact]
    public void Anmeldung_nur_mit_401_ist_ein_Fehler_mit_Hinweis_auf_die_Sperre_der_Fritzbox()
    {
        Zum(1700000000, "REGISTER sip:192.0.2.1 SIP/2.0", "1 REGISTER", callId: "reg1");
        Vom(1700000000.1, "SIP/2.0 401 Unauthorized", "1 REGISTER", callId: "reg1");
        Zum(1700000000.2, "REGISTER sip:192.0.2.1 SIP/2.0", "2 REGISTER", callId: "reg1");
        Vom(1700000000.3, "SIP/2.0 401 Unauthorized", "2 REGISTER", callId: "reg1");
        var aus = Lauf();
        Assert.Contains("[FEHLER] Die Anmeldung am Router wird nur mit „Anmeldung verlangt“ (401) beantwortet", aus);
        Assert.Contains("sperrt IP-Telefone", aus);
    }

    [Fact]
    public void Anmeldung_mit_401_und_danach_200_ist_in_Ordnung_403_ist_ein_Fehler()
    {
        Zum(1700000000, "REGISTER sip:192.0.2.1 SIP/2.0", "1 REGISTER", callId: "reg1");
        Vom(1700000000.1, "SIP/2.0 401 Unauthorized", "1 REGISTER", callId: "reg1");
        Vom(1700000000.3, "SIP/2.0 200 OK", "2 REGISTER", callId: "reg1");
        Assert.Contains("[OK] Anmeldung am Router (REGISTER) wurde bestätigt", Lauf());

        _sip.Clear();
        Zum(1700000000, "REGISTER sip:192.0.2.1 SIP/2.0", "1 REGISTER", callId: "reg2");
        Vom(1700000000.1, "SIP/2.0 403 Forbidden", "1 REGISTER", callId: "reg2");
        Assert.Contains("[FEHLER] Die Anmeldung am Router wurde mit 403 abgelehnt", Lauf());
    }

    [Fact]
    public void Fehlercodes_des_Anrufs_werden_uebersetzt_besetzt_ist_nur_eine_Information()
    {
        Zum(1700000001, "INVITE sip:**610@192.0.2.1 SIP/2.0", "1 INVITE", Sdp(Eigen, 40000));
        Vom(1700000002, "SIP/2.0 404 Not Found", "1 INVITE");
        var aus = Lauf();
        Assert.Contains("[FEHLER] Anruf 1 (ausgehend) scheitert mit Code 404: Rufnummer nicht gefunden.", aus);

        _sip.Clear();
        Zum(1700000001, "INVITE sip:**610@192.0.2.1 SIP/2.0", "1 INVITE", Sdp(Eigen, 40000));
        Vom(1700000002, "SIP/2.0 486 Busy Here", "1 INVITE");
        aus = Lauf();
        Assert.Contains("[INFO] Anruf 1 (ausgehend): besetzt (486).", aus);
        Assert.DoesNotContain("[FEHLER]", aus);

        _sip.Clear();
        Zum(1700000001, "INVITE sip:**610@192.0.2.1 SIP/2.0", "1 INVITE", Sdp(Eigen, 40000));
        Vom(1700000002, "SIP/2.0 488 Not Acceptable Here", "1 INVITE");
        Assert.Contains("Medienvereinbarung abgelehnt (der Codec passt nicht)", Lauf());
    }

    [Fact]
    public void Eingehender_angenommener_Anruf_wird_dem_Softphone_zugeschrieben()
    {
        // Wie der echte Lauf am 23.12.2026: Anruf von einem anderen Telefon, das Softphone nimmt an.
        Vom(1700000001, "INVITE sip:alice@192.0.2.50 SIP/2.0", "7 INVITE", Sdp(Router, 7078), "in1");
        Zum(1700000001.1, "SIP/2.0 180 Ringing", "7 INVITE", callId: "in1");
        Zum(1700000003, "SIP/2.0 200 OK", "7 INVITE", Sdp(Eigen, 40000), "in1");
        Vom(1700000003.1, "ACK sip:alice@192.0.2.50 SIP/2.0", "7 ACK", callId: "in1");
        Ton(600, 600);
        Vom(1700000020, "BYE sip:alice@192.0.2.50 SIP/2.0", "8 BYE", callId: "in1");
        var aus = Lauf();
        Assert.Contains("[OK] Anruf 1 (eingehend): vom Softphone angenommen (200 OK), ACK gesehen, beendet (BYE).", aus);
        Assert.Contains("[OK] Der Ton fließt in beide Richtungen: 600 Pakete zum Server und 600 vom Server", aus);
        Assert.DoesNotContain("alice", aus);
        Assert.Equal(Status.Ok, Bewerten(aus));
    }

    [Fact]
    public void Eingehender_Anruf_ohne_Antwort_des_Programms_ist_ein_Fehler()
    {
        Vom(1700000001, "INVITE sip:alice@192.0.2.50 SIP/2.0", "7 INVITE", Sdp(Router, 7078), "in1");
        var aus = Lauf();
        Assert.Contains("[FEHLER] Anruf 1 (eingehend): Der Anruf kam beim Rechner an, das Programm hat nicht geantwortet.", aus);
        Assert.Contains("Firewall", aus);
    }

    [Fact]
    public void Ohne_SIP_Verkehr_gibt_es_eine_Warnung_mit_moeglichen_Gruenden()
    {
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Während der Aufnahme wurde kein SIP-Verkehr mit dem Server gesehen.", aus);
    }

    [Fact]
    public void Nur_Anmeldung_ohne_Anruf_ist_ein_Hinweis_kein_Fehler()
    {
        Zum(1700000000, "REGISTER sip:192.0.2.1 SIP/2.0", "1 REGISTER", callId: "reg1");
        Vom(1700000000.1, "SIP/2.0 200 OK", "1 REGISTER", callId: "reg1");
        var aus = Lauf();
        Assert.Contains("[INFO] Es wurde kein Anruf gesehen", aus);
        Assert.DoesNotContain("[FEHLER]", aus);
    }

    [Fact]
    public void Zu_kurzer_Anruf_wird_nicht_bewertet()
    {
        Anruf(aus: 20, ein: 20);
        var aus = Lauf();
        Assert.Contains("[INFO] Zu wenig Ton für ein Urteil", aus);
        Assert.DoesNotContain("[FEHLER]", aus);
    }

    [Fact]
    public void Fehler_im_Audiostrom_werden_gemeldet()
    {
        Anruf();
        _pwtop = Top(("R", 4800, 7, "Zoiper"));
        Assert.Contains("[WARNUNG] Der Audiostrom von „Zoiper“ (7) meldet Fehler", Lauf());
    }

    [Fact]
    public void Manifest_verlangt_Administratorrechte_und_hat_Platzhalter_fuer_Windows()
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var m = module.Single(x => x.Id == "netz.sip-anruf");
        Assert.Equal(new[] { "server", "dauer", "bereit" }, m.Parameter.Select(p => p.Name).ToArray());
        Assert.Equal("nein", m.Parameter.Single(p => p.Name == "bereit").Standard);
        Assert.True(m.Schritte.Single(x => x.Os == "linux").Admin);
        var res = new SchrittErgebnis { Ausgabe = "NUR_LINUX\n", ExitCode = 0 };
        ModulAusfuehrer.Bewerten(m.Schritte.Single(x => x.Os == "windows"), res);
        Assert.Equal(Status.Uebersprungen, res.Status);
    }
}
