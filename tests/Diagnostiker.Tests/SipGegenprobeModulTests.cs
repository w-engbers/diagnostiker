using System.Diagnostics;
using Diagnostiker.Kern;

namespace Diagnostiker.Tests;

/// <summary>
/// Prüft module/netz/sip-gegenprobe.sh. baresip, tcpdump und die Systemwerkzeuge sind Attrappen; hier geht es um die Eingabeprüfung,
/// die Sperre für Notruf- und Zusatzkosten-Nummern, den Umgang mit den Zugangsdaten und den Abbruch nach dem ersten Fehlschlag.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class SipGegenprobeModulTests : IDisposable
{
    const string Kennwort = "Ge;heim #1 +x", Benutzer = "benutzer620";
    readonly string _ordner = Directory.CreateTempSubdirectory("sipgegen").FullName;
    string Bin => Path.Combine(_ordner, "bin");
    string Werk => Path.Combine(_ordner, "werk");
    string Zwischen => Path.Combine(_ordner, "tmp");
    string Module => Path.Combine(_ordner, "module");

    public SipGegenprobeModulTests()
    {
        foreach (var d in new[] { Bin, Werk, Zwischen, Module }) Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(Module, "aufile.so"), "");
        foreach (var n in new[] { "sh", "awk", "sed", "head", "cat", "mktemp", "mkdir", "chmod", "rm", "timeout", "python3", "env", "dirname", "cp", "grep", "sleep", "kill", "printf", "ls", "date", "tr" })
            foreach (var d in new[] { "/usr/bin", "/bin" })
                if (File.Exists(Path.Combine(d, n))) { File.CreateSymbolicLink(Path.Combine(Werk, n), Path.Combine(d, n)); break; }
    }

    public void Dispose() => Directory.Delete(_ordner, true);

    static void Attrappe(string bin, string name, string inhalt)
    {
        var p = Path.Combine(bin, name);
        File.WriteAllText(p, "#!/bin/sh\n" + inhalt + "\n");
        File.SetUnixFileMode(p, (UnixFileMode)0b111_101_101);
    }

    string Lauf(string ziel, string bereit = "ja", string benutzer = Benutzer, string kennwort = Kennwort, string server = "192.0.2.1",
                string baresip = "", bool root = true, bool mitBaresip = true)
    {
        Attrappe(Bin, "id", $"case \"$1\" in -u) echo {(root ? 0 : 1000)};; *) echo uid;; esac");
        Attrappe(Bin, "tcpdump", "exit 1");
        if (mitBaresip) Attrappe(Bin, "baresip", baresip);
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "netz", "sip-gegenprobe.sh"));
        psi.ArgumentList.Add(server);
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add(bereit);
        psi.Environment["PATH"] = Bin + ":" + Werk;
        psi.Environment["TMPDIR"] = Zwischen;
        psi.Environment["DIAGNOSTIKER_SIP_MINDAUER"] = "1";
        psi.Environment["DIAGNOSTIKER_SIP_MODULPFAD"] = Module;
        psi.Environment["DIAGNOSTIKER_PARAM_BENUTZER"] = benutzer;
        psi.Environment["DIAGNOSTIKER_PARAM_KENNWORT"] = kennwort;
        psi.Environment["DIAGNOSTIKER_PARAM_ZIEL"] = ziel;
        using var p = Process.Start(psi)!;
        var aus = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return aus;
    }

    static Status Bewerten(string aus)
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var s = module.Single(m => m.Id == "netz.sip-gegenprobe").Schritte.Single(x => x.Os == "linux");
        var res = new SchrittErgebnis { Ausgabe = aus, ExitCode = 0 };
        ModulAusfuehrer.Bewerten(s, res);
        return res.Status;
    }

    [Fact]
    public void Manifest_haelt_Zugangsdaten_geheim_und_fragt_nach_Bestaetigung()
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var m = module.Single(x => x.Id == "netz.sip-gegenprobe");
        foreach (var n in new[] { "benutzer", "kennwort", "ziel" })
            Assert.True(m.Parameter.Single(p => p.Name == n).Geheim, n);
        Assert.Equal("nein", m.Parameter.Single(p => p.Name == "bereit").Standard);
        var linux = m.Schritte.Single(s => s.Os == "linux");
        Assert.True(linux.Admin);
        Assert.DoesNotContain(linux.Argumente, a => a.Contains("{benutzer}") || a.Contains("{kennwort}") || a.Contains("{ziel}"));
    }

    [Fact]
    public void Ohne_Bestaetigung_wird_nichts_gewaehlt()
    {
        var aus = Lauf("621", bereit: "nein", baresip: "touch " + Path.Combine("/", "nonexistent-marker"));
        Assert.Contains("nicht gestartet", aus);
        Assert.Equal(Status.Info, Bewerten(aus));
    }

    [Theory]
    [InlineData("112")] [InlineData("110")] [InlineData("+49112")] [InlineData("0049110")] [InlineData("116117")] [InlineData("19222")]
    public void Notrufnummern_werden_nie_gewaehlt(string ziel)
    {
        var aus = Lauf(ziel);
        Assert.Contains("Notrufnummern", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Theory]
    [InlineData("0900123456")] [InlineData("01805123456")] [InlineData("+49900123456")] [InlineData("11880")] [InlineData("0137123")] [InlineData("032123456")] [InlineData("0700123456")]
    public void Nummern_mit_Zusatzkosten_werden_nie_gewaehlt(string ziel)
    {
        var aus = Lauf(ziel);
        Assert.Contains("Zusatzkosten", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Theory]
    [InlineData("a b")] [InlineData("1;rm")] [InlineData("")] [InlineData("1$(id)")]
    public void Ungueltiges_Ziel_wird_abgelehnt(string ziel) => Assert.Contains("Zielnummer", Lauf(ziel));

    [Theory]
    [InlineData("x\"y")] [InlineData("x\\y")] [InlineData("")] [InlineData("x\ny")] [InlineData("x\ry")]
    public void Unzulaessiges_Kennwort_wird_abgelehnt_und_nicht_ausgegeben(string kennwort)
    {
        var aus = Lauf("621", kennwort: kennwort);
        Assert.Contains("[FEHLER]", aus);
        if (kennwort.Length > 1) Assert.DoesNotContain(kennwort, aus);
    }

    [Theory]
    [InlineData("a b")] [InlineData("")] [InlineData("a@b")] [InlineData("a;b")]
    public void Unzulaessiger_Benutzer_wird_abgelehnt(string benutzer) => Assert.Contains("Benutzername", Lauf("621", benutzer: benutzer));

    [Theory]
    [InlineData("a b")] [InlineData("a;b")] [InlineData("a/b")]
    public void Unzulaessiger_Server_wird_abgelehnt(string server) => Assert.Contains("Servername", Lauf("621", server: server));

    [Fact]
    public void Ohne_Root_wird_gewarnt()
    {
        var aus = Lauf("621", root: false);
        Assert.Contains("Administratorrechte", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Fehlendes_baresip_wird_gemeldet()
    {
        var aus = Lauf("621", mitBaresip: false);
        Assert.Contains("baresip fehlt", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Nach_dem_ersten_Fehlschlag_wird_baresip_beendet_und_alles_geloescht()
    {
        // Attrappe: schreibt die Zugangsdatei in die Ausgabe-Datei NICHT, meldet aber Bereitschaft, Wählen und einen 401-Fehler und wartet dann lange.
        var bs = "echo 'baresip is ready.'; echo 'call: connecting to sip:x'; echo 'reg: sip:x (prio 0): 401 Unauthorized'; sleep 60";
        var sw = Stopwatch.StartNew();
        var aus = Lauf("621", baresip: bs);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(40), "baresip wurde nicht rechtzeitig beendet: " + sw.Elapsed);
        Assert.Contains("sofort beendet", aus);
        Assert.DoesNotContain(Kennwort, aus);
        Assert.DoesNotContain(Benutzer, aus);
        Assert.Empty(Directory.GetFileSystemEntries(Zwischen));
        Assert.Contains("gelöscht", aus);
    }

    [Fact]
    public void Konfiguration_enthaelt_Zugangsdaten_nur_im_Zwischenordner_mit_Rechten_nur_fuer_den_Eigentuemer()
    {
        var protokoll = Path.Combine(_ordner, "konto.txt");
        // Attrappe liest die accounts-Datei und deren Rechte, bevor sie endet
        var bs = "d=; p=; for a in \"$@\"; do [ \"$p\" = -f ] && d=$a; p=$a; done; " +
                 $"cp \"$d/accounts\" '{protokoll}'; ls -l \"$d/accounts\" > '{protokoll}.rechte'; echo 'baresip is ready.'; echo 'call: connecting to x'";
        var aus = Lauf("621", baresip: bs);
        var konto = File.ReadAllText(protokoll);
        Assert.Contains($"<sip:{Benutzer}@192.0.2.1>", konto);
        Assert.Contains(Kennwort, konto);
        Assert.DoesNotContain(Kennwort, aus);
        Assert.StartsWith("-rw-------", File.ReadAllText(protokoll + ".rechte"));
        Assert.Empty(Directory.GetFileSystemEntries(Zwischen));
    }
}
