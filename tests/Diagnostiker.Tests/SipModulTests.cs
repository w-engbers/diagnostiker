using System.Diagnostics;
using Diagnostiker.Kern;

namespace Diagnostiker.Tests;

/// <summary>Prüft module/netz/sip.sh mit Attrappen für getent, ping, ip, ss und systemctl sowie nachgebautem /proc und /etc.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class SipModulTests : IDisposable
{
    readonly string _ordner = Directory.CreateTempSubdirectory("siptest").FullName;
    string Bin => Path.Combine(_ordner, "bin");
    string Werkzeuge => Path.Combine(_ordner, "werk");
    string Proc => Path.Combine(_ordner, "proc");
    string Etc => Path.Combine(_ordner, "etc");
    string Heim => Path.Combine(_ordner, "heim");

    string _v4 = "192.0.2.1 STREAM fritz.box\n";
    string _v6 = "";
    bool _pingOk = true;
    string _route = "192.0.2.1 dev eno1 src 192.0.2.50 uid 1000";
    string _adressen = "lo UNKNOWN 127.0.0.1/8\neno1 UP 192.0.2.50/24";
    string _ss = "";
    string _ufwAktiv = "inactive";
    string _firewalld = "inactive";

    public SipModulTests()
    {
        foreach (var d in new[] { Bin, Werkzeuge, Proc, Etc, Heim })
            Directory.CreateDirectory(d);
        foreach (var n in new[] { "sh", "awk", "sort", "head", "tr", "grep", "sed", "cat", "wc", "basename" })
            foreach (var d in new[] { "/usr/bin", "/bin" })
                if (File.Exists(Path.Combine(d, n))) { File.CreateSymbolicLink(Path.Combine(Werkzeuge, n), Path.Combine(d, n)); break; }
        Datei(Etc, "ufw/ufw.conf", "ENABLED=no\nLOGLEVEL=low\n");
    }

    public void Dispose() => Directory.Delete(_ordner, true);

    static void Datei(string wurzel, string rel, string inhalt)
    {
        var p = Path.Combine(wurzel, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, inhalt);
    }

    void Prozess(int pid, string name, string? umgebung = null)
    {
        Datei(Proc, $"{pid}/comm", name + "\n");
        Datei(Proc, $"{pid}/environ", umgebung ?? "PATH=/usr/bin\0");
    }

    void Attrappe(string name, string inhalt)
    {
        var p = Path.Combine(Bin, name);
        File.WriteAllText(p, "#!/bin/sh\n" + inhalt + "\n");
        File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    string Lauf(string server = "fritz.box")
    {
        File.WriteAllText(Path.Combine(_ordner, "v4.txt"), _v4);
        File.WriteAllText(Path.Combine(_ordner, "v6.txt"), _v6);
        File.WriteAllText(Path.Combine(_ordner, "route.txt"), _route);
        File.WriteAllText(Path.Combine(_ordner, "adressen.txt"), _adressen + "\n");
        File.WriteAllText(Path.Combine(_ordner, "ss.txt"), _ss);
        Attrappe("getent", $"case \"$1\" in ahostsv4) cat '{_ordner}/v4.txt';; ahostsv6) cat '{_ordner}/v6.txt';; esac");
        Attrappe("ping", _pingOk ? "exit 0" : "exit 1");
        Attrappe("ip", $"case \"$1\" in route) cat '{_ordner}/route.txt';; *) cat '{_ordner}/adressen.txt';; esac");
        Attrappe("ss", $"cat '{_ordner}/ss.txt'");
        Attrappe("systemctl", $"case \"$2\" in ufw) echo {_ufwAktiv};; firewalld) echo {_firewalld};; esac");
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "netz", "sip.sh"));
        psi.ArgumentList.Add(server);
        psi.Environment["PATH"] = Bin + ":" + Werkzeuge;
        psi.Environment["DIAGNOSTIKER_PROC"] = Proc;
        psi.Environment["DIAGNOSTIKER_ETC"] = Etc;
        psi.Environment["HOME"] = Heim;
        using var p = Process.Start(psi)!;
        var aus = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return aus;
    }

    static Status Bewerten(string aus)
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var s = module.Single(m => m.Id == "netz.sip").Schritte.Single(x => x.Os == "linux");
        var res = new SchrittErgebnis { Ausgabe = aus, ExitCode = 0 };
        ModulAusfuehrer.Bewerten(s, res);
        return res.Status;
    }

    [Fact]
    public void Gesunder_Aufbau_mit_Softphone_ist_in_Ordnung()
    {
        _ss = "UNCONN 0 0 0.0.0.0:5060 0.0.0.0:* users:((\"zoiper\",pid=4000,fd=58))\n";
        Prozess(4000, "zoiper");
        var aus = Lauf();
        Assert.Contains("[OK] Der Name fritz.box löst auf IPv4 auf: 192.0.2.1.", aus);
        Assert.Contains("[OK] Der Server 192.0.2.1 antwortet auf Ping.", aus);
        Assert.Contains("[OK] Eigene Adresse zum Server: 192.0.2.50 (Schnittstelle eno1).", aus);
        Assert.Contains("[OK] Die Firewall (ufw) ist ausgeschaltet (ENABLED=no", aus);
        Assert.Contains("[OK] Das Programm „zoiper“ lauscht auf UDP 5060 (SIP).", aus);
        Assert.Equal(Status.Ok, Bewerten(aus));
    }

    [Fact]
    public void Dienst_ufw_aktiv_bei_ENABLED_no_ist_keine_Firewall()
    {
        _ufwAktiv = "active";
        var aus = Lauf();
        Assert.Contains("ENABLED=no", aus);
        Assert.DoesNotContain("[WARNUNG]", aus);
    }

    [Fact]
    public void Eingeschaltete_Firewall_wird_gewarnt_mit_Regel_nur_fuer_den_Router()
    {
        Datei(Etc, "ufw/ufw.conf", "ENABLED=yes\n");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Die Firewall (ufw) ist eingeschaltet", aus);
        Assert.Contains("sudo ufw allow from 192.0.2.1 to any proto udp", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Laufende_firewalld_wird_gewarnt()
    {
        _firewalld = "active";
        Assert.Contains("[WARNUNG] Die Firewall firewalld läuft", Lauf());
    }

    [Fact]
    public void Name_nur_auf_IPv6_ist_eine_Warnung_und_zeigt_die_Adresse_nicht()
    {
        _v4 = ""; _v6 = "2001:db8::1 STREAM fritz.box\n";
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Der Name fritz.box löst nur auf IPv6 auf", aus);
        Assert.DoesNotContain("2001:db8", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void IPv4_und_IPv6_ergibt_nur_einen_Hinweis_ohne_die_IPv6_Adresse()
    {
        _v6 = "2001:db8::1 STREAM fritz.box\n::ffff:192.0.2.1 STREAM fritz.box\n";
        var aus = Lauf();
        Assert.Contains("löst auch auf IPv6 auf (1 Adresse(n))", aus);
        Assert.DoesNotContain("2001:db8", aus);
    }

    [Fact]
    public void Nicht_aufloesbarer_Name_ist_ein_Fehler()
    {
        _v4 = ""; _v6 = "";
        var aus = Lauf();
        Assert.Contains("[FEHLER] Der Name fritz.box lässt sich nicht auflösen", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void IPv4_Adresse_als_Server_wird_gelobt_und_nicht_nachgeschlagen()
    {
        _v4 = ""; // getent würde nichts liefern
        var aus = Lauf("192.0.2.9");
        Assert.Contains("[OK] Als Server ist eine IPv4-Adresse eingetragen (192.0.2.9)", aus);
        Assert.DoesNotContain("löst", aus);
    }

    [Fact]
    public void Unzulaessige_Zeichen_im_Servernamen_werden_abgewiesen()
    {
        var aus = Lauf("fritz.box;rm -rf /");
        Assert.Contains("[FEHLER] Der Servername", aus);
        Assert.DoesNotContain("löst", aus);
    }

    [Fact]
    public void Router_ohne_Antwort_ist_ein_Fehler()
    {
        _pingOk = false;
        var aus = Lauf();
        Assert.Contains("[FEHLER] Der Server 192.0.2.1 antwortet nicht auf Ping", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Weg_ueber_ein_VPN_wird_gewarnt()
    {
        _route = "192.0.2.1 dev wg0 src 10.8.0.2 uid 1000";
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Der Weg zum Server 192.0.2.1 führt über die Schnittstelle wg0 (VPN)", aus);
    }

    [Fact]
    public void Weitere_aktive_Schnittstellen_werden_als_Hinweis_genannt()
    {
        _adressen = "lo UNKNOWN 127.0.0.1/8\neno1 UP 192.0.2.50/24\ndocker0 UP 172.17.0.1/16\nvirbr0 DOWN 192.168.122.1/24";
        var aus = Lauf();
        Assert.Contains("[INFO] Weitere aktive Netzschnittstellen: docker0.", aus);
        Assert.DoesNotContain("virbr0", aus);
    }

    [Fact]
    public void Ohne_Programm_auf_5060_und_ohne_Softphone_gibt_es_Hinweise()
    {
        var aus = Lauf();
        Assert.Contains("[INFO] Kein Programm lauscht auf UDP 5060", aus);
        Assert.Contains("[INFO] Es läuft kein bekanntes Softphone", aus);
    }

    [Fact]
    public void Softphone_ohne_Puffervorgabe_unter_PipeWire_bekommt_den_Hinweis_mit_Vorgabe_ist_es_in_Ordnung()
    {
        Attrappe("wpctl", "exit 0");
        Prozess(4000, "zoiper");
        Assert.Contains("[INFO] Softphone „zoiper“ läuft ohne PULSE_LATENCY_MSEC", Lauf());
        Prozess(4000, "zoiper", "PULSE_LATENCY_MSEC=30\0PATH=/usr/bin\0");
        Assert.Contains("[OK] Softphone „zoiper“ läuft und wurde mit PULSE_LATENCY_MSEC gestartet", Lauf());
    }

    [Fact]
    public void Kindprozesse_gleichen_Namens_werden_nur_einmal_gemeldet()
    {
        Prozess(4000, "zoiper"); Prozess(4001, "zoiper"); Prozess(4002, "Zoiper5");
        var aus = Lauf();
        Assert.Equal(1, aus.Split("Softphone „zoiper“").Length - 1);
        Assert.Contains("Softphone „Zoiper5“", aus);
    }

    [Fact]
    public void Autostart_eines_Softphones_ohne_Puffervorgabe_wird_gemeldet()
    {
        Attrappe("wpctl", "exit 0");
        Datei(Heim, ".config/autostart/Zoiper5.desktop", "[Desktop Entry]\nExec=/opt/zoiper5/zoiper\n");
        var aus = Lauf();
        Assert.Contains("[INFO] Autostart Zoiper5.desktop: ohne PULSE_LATENCY_MSEC", aus);
        Datei(Heim, ".config/autostart/Zoiper5.desktop", "[Desktop Entry]\nExec=env PULSE_LATENCY_MSEC=30 /opt/zoiper5/zoiper\n");
        Assert.Contains("[OK] Autostart Zoiper5.desktop: mit PULSE_LATENCY_MSEC.", Lauf());
    }

    [Fact]
    public void Das_Modul_fragt_nur_nach_dem_Server_und_nicht_geheim()
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var m = module.Single(x => x.Id == "netz.sip");
        var p = Assert.Single(m.Parameter);
        Assert.Equal("server", p.Name);
        Assert.False(p.Geheim);
    }
}
