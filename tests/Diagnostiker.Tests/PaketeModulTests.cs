using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Diagnostiker.Kern;

namespace Diagnostiker.Tests;

/// <summary>Prüft module/system/pakete.sh und pakete-quellen.py mit nachgebautem /etc, /var und /proc sowie Attrappen für apt-get, dpkg, apt-mark, df und gpg.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class PaketeModulTests : IDisposable
{
    readonly string _ordner = Directory.CreateTempSubdirectory("paketetest").FullName;
    string Bin => Path.Combine(_ordner, "bin");
    string Werkzeuge => Path.Combine(_ordner, "werk");
    string Proc => Path.Combine(_ordner, "proc");
    string Etc => Path.Combine(_ordner, "etc");
    string Var => Path.Combine(_ordner, "var");
    string Schluessel => Path.Combine(_ordner, "keys");
    string Heim => Path.Combine(_ordner, "heim");

    string _aptAusgabe = "Reading package lists...\nBuilding dependency tree...\nReading state information...\n";
    int _aptExit = 0;
    string _audit = "";
    string _holds = "";
    string _df = "Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/x 100000000 1000 50000000 2% /\n/dev/y 1000000 1000 900000 1% /boot\n";
    string _gpg = "pub:-:255:22:ABCDEF0123456789:1500000000:::-:::scESC:::::::\n";

    public PaketeModulTests()
    {
        foreach (var d in new[] { Bin, Werkzeuge, Proc, Etc, Var, Schluessel, Heim })
            Directory.CreateDirectory(d);
        foreach (var n in new[] { "sh", "awk", "sort", "head", "tr", "grep", "sed", "cat", "wc", "basename", "dirname", "mktemp", "mkdir",
                                  "rm", "date", "stat", "find", "cut", "timeout", "uniq", "python3", "env" })
            foreach (var d in new[] { "/usr/bin", "/bin" })
                if (File.Exists(Path.Combine(d, n))) { File.CreateSymbolicLink(Path.Combine(Werkzeuge, n), Path.Combine(d, n)); break; }
        Datei(Etc, "os-release", "PRETTY_NAME=\"Ubuntu 26.04 LTS\"\nVERSION_CODENAME=resolute\nUBUNTU_CODENAME=resolute\n");
        Directory.CreateDirectory(Path.Combine(Etc, "apt", "sources.list.d"));
        Datei(Var, "lib/apt/lists/archive.ubuntu.com_InRelease", "x");
        Datei(Etc, "apt/sources.list.d/ubuntu.sources",
            "Types: deb\nURIs: http://archive.ubuntu.com/ubuntu/\nSuites: resolute resolute-updates\nComponents: main universe\n" +
            $"Signed-By: {Schluessel}/ubuntu.gpg\n");
        Datei(Schluessel, "ubuntu.gpg", "x");
    }

    public void Dispose() => Directory.Delete(_ordner, true);

    static void Datei(string wurzel, string rel, string inhalt)
    {
        var p = Path.Combine(wurzel, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, inhalt);
    }

    void Quelle(string name, string inhalt) => Datei(Etc, "apt/sources.list.d/" + name, inhalt);

    string Key(string name) { Datei(Schluessel, name, "x"); return Path.Combine(Schluessel, name); }

    void Prozess(int pid, string name) => Datei(Proc, $"{pid}/comm", name + "\n");

    void Attrappe(string name, string inhalt)
    {
        var p = Path.Combine(Bin, name);
        File.WriteAllText(p, "#!/bin/sh\n" + inhalt + "\n");
        File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    string Lauf(string online = "nein", bool apt = true)
    {
        File.WriteAllText(Path.Combine(_ordner, "apt.txt"), _aptAusgabe);
        File.WriteAllText(Path.Combine(_ordner, "audit.txt"), _audit);
        File.WriteAllText(Path.Combine(_ordner, "holds.txt"), _holds);
        File.WriteAllText(Path.Combine(_ordner, "df.txt"), _df);
        File.WriteAllText(Path.Combine(_ordner, "gpg.txt"), _gpg);
        if (apt) Attrappe("apt-get", $"cat '{_ordner}/apt.txt'; exit {_aptExit}");
        Attrappe("dpkg", $"cat '{_ordner}/audit.txt'");
        Attrappe("apt-mark", $"cat '{_ordner}/holds.txt'");
        Attrappe("df", $"cat '{_ordner}/df.txt'");
        Attrappe("gpg", $"cat '{_ordner}/gpg.txt'");
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "system", "pakete.sh"));
        psi.ArgumentList.Add(online);
        psi.Environment["PATH"] = Bin + ":" + Werkzeuge;
        psi.Environment["DIAGNOSTIKER_ETC"] = Etc;
        psi.Environment["DIAGNOSTIKER_VAR"] = Var;
        psi.Environment["DIAGNOSTIKER_PROC"] = Proc;
        psi.Environment["HOME"] = Heim;
        using var p = Process.Start(psi)!;
        var aus = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return aus;
    }

    static Status Bewerten(string aus)
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var s = module.Single(m => m.Id == "system.pakete").Schritte.Single(x => x.Os == "linux");
        var res = new SchrittErgebnis { Ausgabe = aus, ExitCode = 0 };
        ModulAusfuehrer.Bewerten(s, res);
        return res.Status;
    }

    [Fact]
    public void Gesundes_System_ist_in_Ordnung()
    {
        var aus = Lauf();
        Assert.Contains("[OK] Kein widersprüchliches Signed-By", aus);
        Assert.Contains("[OK] Keine doppelten Quellen.", aus);
        Assert.Contains("[OK] Die 1 verwendeten Schlüsseldateien sind vorhanden und gültig.", aus);
        Assert.Contains("[OK] apt liest Quellen und Paketlisten ohne Fehler", aus);
        Assert.Contains("[OK] dpkg findet keine unterbrochenen Vorgänge", aus);
        Assert.DoesNotContain("[WARNUNG]", aus);
        Assert.DoesNotContain("[FEHLER]", aus);
        Assert.Equal(Status.Ok, Bewerten(aus));
    }

    [Fact]
    public void Widerspruch_im_Signed_By_wird_mit_beiden_Dateien_als_Fehler_gemeldet()
    {
        Quelle("dienst.sources", $"Types: deb\nURIs: https://example.invalid/repo/\nSuites: stable\nComponents: main\nSigned-By: {Key("a.gpg")}\n");
        Quelle("dienst.list", $"deb [arch=amd64 signed-by={Key("b.gpg")}] https://example.invalid/repo stable main\n");
        _aptAusgabe = "E: Conflicting values set for option Signed-By regarding source https://example.invalid/repo/ stable: a != b\nE: The list of sources could not be read.\n";
        _aptExit = 100;
        var aus = Lauf();
        Assert.Contains("[FEHLER] Widersprüchliches Signed-By für https://example.invalid/repo (stable)", aus);
        Assert.Contains("dienst.sources", aus);
        Assert.Contains("dienst.list", aus);
        Assert.Contains("[FEHLER] apt meldet: E: Conflicting values set for option Signed-By", aus);
        Assert.Contains("Cloud-Client", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Gleiche_Quelle_mit_gleichem_Schluessel_ist_nur_doppelt()
    {
        var k = Key("a.gpg");
        Quelle("eins.list", $"deb [signed-by={k}] https://example.invalid/repo stable main\n");
        Quelle("zwei.list", $"deb [signed-by={k}] https://example.invalid/repo/ stable main\n");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Die Quelle https://example.invalid/repo stable main ist 2-mal eingetragen", aus);
        Assert.DoesNotContain("[FEHLER]", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Signed_By_nur_teilweise_gesetzt_ist_nur_ein_Hinweis_weil_apt_dort_keinen_Fehler_meldet()
    {
        Quelle("eins.list", $"deb [signed-by={Key("a.gpg")}] https://example.invalid/repo stable main\n");
        Quelle("zwei.list", "deb https://example.invalid/repo stable contrib\n");
        var aus = Lauf();
        Assert.Contains("[INFO] Für https://example.invalid/repo (stable) steht Signed-By nur in einem Teil der Einträge", aus);
        Assert.DoesNotContain("[FEHLER]", aus);
        Assert.DoesNotContain("Conflicting", aus);
    }

    [Fact]
    public void Ausgeschaltete_Quelle_zaehlt_nicht()
    {
        Quelle("dienst.sources", $"Types: deb\nURIs: https://example.invalid/repo/\nSuites: stable\nComponents: main\nSigned-By: {Key("a.gpg")}\n");
        Quelle("alt.sources", $"Enabled: no\nTypes: deb\nURIs: https://example.invalid/repo/\nSuites: stable\nComponents: main\nSigned-By: {Key("b.gpg")}\n");
        var aus = Lauf();
        Assert.Contains("[OK] Kein widersprüchliches Signed-By", aus);
        Assert.Contains("(1 weitere ausgeschaltet)", aus);
    }

    [Fact]
    public void Fehlende_Schluesseldatei_ist_ein_Fehler()
    {
        Quelle("dienst.sources", $"Types: deb\nURIs: https://example.invalid/repo/\nSuites: stable\nComponents: main\nSigned-By: {Schluessel}/gibtsnicht.gpg\n");
        var aus = Lauf();
        Assert.Contains("[FEHLER] Die Schlüsseldatei " + Schluessel + "/gibtsnicht.gpg fehlt", aus);
        Assert.Contains("dienst.sources", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Abgelaufener_Schluessel_wird_gewarnt()
    {
        _gpg = "pub:e:255:22:ABCDEF0123456789:1500000000:1600000000::-:::scESC:::::::\n";
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Der Schlüssel in " + Schluessel + "/ubuntu.gpg ist abgelaufen oder widerrufen", aus);
    }

    [Fact]
    public void Unlesbarer_Schluessel_wird_gewarnt()
    {
        _gpg = "";
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Die Schlüsseldatei " + Schluessel + "/ubuntu.gpg lässt sich nicht lesen", aus);
    }

    [Fact]
    public void Systemquelle_mit_altem_Release_ist_Warnung_Fremdquelle_nur_Info()
    {
        Quelle("alt.list", "deb http://archive.ubuntu.com/ubuntu jammy-updates main\n");
        Quelle("ppa.list", "deb https://ppa.launchpadcontent.net/jemand/ppa/ubuntu jammy main\n");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Systemquelle http://archive.ubuntu.com/ubuntu in /apt/sources.list.d/alt.list nennt „jammy-updates“, das System ist aber „resolute“", aus);
        Assert.Contains("[INFO] Die Quelle https://ppa.launchpadcontent.net/jemand/ppa/ubuntu in /apt/sources.list.d/ppa.list nennt „jammy“", aus);
    }

    [Fact]
    public void Eigene_Suite_wie_stable_ist_kein_alter_Release_Name()
    {
        Quelle("dienst.list", "deb https://example.invalid/repo stable main\n");
        var aus = Lauf();
        Assert.DoesNotContain("nennt „stable“", aus);
        Assert.DoesNotContain("[WARNUNG]", aus);
    }

    [Fact]
    public void Installationsmedium_und_ungepruefte_Quelle_werden_gewarnt()
    {
        Quelle("medium.list", "deb cdrom:[Ubuntu 22.04]/ jammy main\n");
        Quelle("roh.list", "deb [trusted=yes] https://example.invalid/roh ./\n");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] In /apt/sources.list.d/medium.list steht das Installationsmedium (cdrom:)", aus);
        Assert.Contains("[WARNUNG] Die Quelle https://example.invalid/roh (/apt/sources.list.d/roh.list) wird ohne Prüfung der Signatur benutzt", aus);
    }

    [Fact]
    public void Zugangsdaten_in_Adressen_erscheinen_nie_in_der_Ausgabe()
    {
        Quelle("privat.list", "deb [trusted=yes] https://benutzer:geheim123@example.invalid/privat stable main\n");
        var aus = Lauf();
        Assert.DoesNotContain("geheim123", aus);
        Assert.DoesNotContain("benutzer:", aus);
        Assert.Contains("https://example.invalid/privat", aus);
    }

    [Fact]
    public void Unterbrochene_dpkg_Vorgaenge_sind_ein_Fehler_mit_Vorschlag()
    {
        _audit = "The following packages are only half configured, probably due to problems\nconfiguring them the first time:\n foo  Beispielpaket\n";
        var aus = Lauf();
        Assert.Contains("[FEHLER] dpkg meldet halb installierte oder halb eingerichtete Pakete", aus);
        Assert.Contains("sudo dpkg --configure -a", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void Gehaltene_Pakete_werden_genannt()
    {
        _holds = "linux-image-generic\nfoo\n";
        var aus = Lauf();
        Assert.Contains("[INFO] 2 Paket(e) sind auf „gehalten“ gestellt", aus);
        Assert.Contains("linux-image-generic", aus);
    }

    [Fact]
    public void Zu_wenig_Platz_auf_boot_wird_gewarnt()
    {
        _df = "Filesystem 1024-blocks Used Available Capacity Mounted on\n/dev/x 100000000 1000 50000000 2% /\n/dev/y 1000000 990000 60000 99% /boot\n";
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Auf /boot sind nur noch 58 MB frei", aus);
        Assert.Contains("autoremove", aus);
    }

    [Fact]
    public void Alte_Paketlisten_und_fehlende_Listen_werden_gemeldet()
    {
        Datei(Var, "lib/apt/periodic/update-success-stamp", "");
        File.SetLastWriteTime(Path.Combine(Var, "lib/apt/periodic/update-success-stamp"), DateTime.Now.AddDays(-100));
        Assert.Contains("[INFO] Der letzte erfolgreiche „apt update“ liegt 100 Tage zurück", Lauf());

        File.Delete(Path.Combine(Var, "lib/apt/lists/archive.ubuntu.com_InRelease"));
        Assert.Contains("[WARNUNG] Es gibt keine heruntergeladenen Paketlisten", Lauf());
    }

    [Fact]
    public void Laufender_Paketvorgang_wird_als_Hinweis_genannt()
    {
        Prozess(4321, "unattended-upgr");
        var aus = Lauf();
        Assert.Contains("[INFO] Gerade läuft ein Paketvorgang (unattended-upgr)", aus);
        Assert.DoesNotContain("[WARNUNG]", aus);
    }

    [Fact]
    public void Altlast_apt_key_wird_als_Hinweis_gemeldet()
    {
        Datei(Etc, "apt/trusted.gpg", new string('x', 200));
        var aus = Lauf();
        Assert.Contains("[INFO] Alter gemeinsamer Schlüsselbund /apt/trusted.gpg (apt-key)", aus);
    }

    [Fact]
    public void Erreichbare_Quelle_ist_in_Ordnung_geschlossener_Port_wird_gewarnt()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var offen = ((IPEndPoint)l.LocalEndpoint).Port;
        var zu = new TcpListener(IPAddress.Loopback, 0);
        zu.Start();
        var geschlossen = ((IPEndPoint)zu.LocalEndpoint).Port;
        zu.Stop();
        try
        {
            File.Delete(Path.Combine(Etc, "apt/sources.list.d/ubuntu.sources"));   // sonst würde das echte Netz mitgeprüft
            Quelle("offen.list", $"deb [trusted=yes] http://127.0.0.1:{offen}/repo stable main\n");
            var aus = Lauf("ja");
            Assert.Contains("[OK] Alle 1 Server der Paketquellen sind erreichbar", aus);

            Quelle("zu.list", $"deb [trusted=yes] http://127.0.0.1:{geschlossen}/repo stable main\n");
            aus = Lauf("ja");
            Assert.Contains($"[WARNUNG] Der Server 127.0.0.1 (Port {geschlossen}) ist nicht erreichbar: Verbindung abgelehnt", aus);
        }
        finally { l.Stop(); }
    }

    [Fact]
    public void Nicht_aufloesbare_Adressen_bedeuten_kein_Netz_und_keine_Einzelwarnungen()
    {
        File.Delete(Path.Combine(Etc, "apt/sources.list.d/ubuntu.sources"));
        Quelle("eins.list", "deb [trusted=yes] http://host1.example.invalid/repo stable main\n");
        Quelle("zwei.list", "deb [trusted=yes] http://host2.example.invalid/repo stable main\n");
        var aus = Lauf("ja");
        Assert.Contains("[INFO] Keine der 2 Quellen-Adressen ließ sich auflösen", aus);
        Assert.DoesNotContain("ist nicht erreichbar", aus);
    }

    [Fact]
    public void Proxy_in_der_apt_Konfiguration_schaltet_die_Netzpruefung_ab()
    {
        Datei(Etc, "apt/apt.conf.d/proxy", "Acquire::http::Proxy \"http://proxy.example.invalid:3128\";\n");
        var aus = Lauf("ja");
        Assert.Contains("[INFO] Für apt ist ein Proxy eingestellt", aus);
    }

    [Fact]
    public void System_ohne_apt_wird_freundlich_uebersprungen()
    {
        Directory.Delete(Path.Combine(Etc, "apt"), true);
        var aus = Lauf();
        Assert.Contains("[INFO] Auf diesem System gibt es kein apt.", aus);
        Assert.DoesNotContain("[FEHLER]", aus);
    }

    [Fact]
    public void Zeitueberschreitung_und_Fehlercode_von_apt_ohne_Meldung_werden_erkannt()
    {
        _aptAusgabe = "";
        _aptExit = 1;
        var aus = Lauf();
        Assert.Contains("[WARNUNG] „apt-get check“ endete mit Fehlercode 1, ohne eine Fehlermeldung auszugeben.", aus);
    }

    [Fact]
    public void Manifest_hat_Windows_Platzhalter_und_den_Parameter_online()
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var m = module.Single(x => x.Id == "system.pakete");
        Assert.Equal("online", m.Parameter.Single().Name);
        Assert.Equal("ja", m.Parameter.Single().Standard);
        var w = m.Schritte.Single(x => x.Os == "windows");
        var res = new SchrittErgebnis { Ausgabe = "NUR_LINUX\n", ExitCode = 0 };
        ModulAusfuehrer.Bewerten(w, res);
        Assert.Equal(Status.Uebersprungen, res.Status);
    }
}
