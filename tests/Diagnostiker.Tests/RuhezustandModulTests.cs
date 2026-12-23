using System.Diagnostics;
using Diagnostiker.Kern;

namespace Diagnostiker.Tests;

/// <summary>Prüft module/system/ruhezustand.sh mit Attrappen für systemctl, busctl, journalctl und date-Eingaben sowie nachgebautem /sys und /etc.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class RuhezustandModulTests : IDisposable
{
    readonly string _ordner = Directory.CreateTempSubdirectory("ruhetest").FullName;
    string Bin => Path.Combine(_ordner, "bin");
    string Werkzeuge => Path.Combine(_ordner, "werk");
    string Sys => Path.Combine(_ordner, "sys");
    string Etc => Path.Combine(_ordner, "etc");

    string _masked = "enabled";
    string _kann = "yes";
    string _sperren = "a(ssssuu) 1 \"shutdown\" \"code\" \"Ensure a clean shutdown\" \"delay\" 1000 1";
    string _pm = "as 0";
    string _journal = "";

    public RuhezustandModulTests()
    {
        foreach (var d in new[] { Bin, Werkzeuge, Sys, Etc }) Directory.CreateDirectory(d);
        foreach (var n in new[] { "sh", "awk", "sed", "grep", "cat", "tr", "head", "cut", "rm", "date", "basename" })
            foreach (var d in new[] { "/usr/bin", "/bin" })
                if (File.Exists(Path.Combine(d, n))) { File.CreateSymbolicLink(Path.Combine(Werkzeuge, n), Path.Combine(d, n)); break; }
        Datei(Sys, "power/mem_sleep", "s2idle [deep]\n");
        Datei(Sys, "power/state", "freeze mem disk\n");
    }

    public void Dispose() => Directory.Delete(_ordner, true);

    static void Datei(string wurzel, string rel, string inhalt)
    {
        var p = Path.Combine(wurzel, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, inhalt);
    }

    void Attrappe(string name, string inhalt)
    {
        var p = Path.Combine(Bin, name);
        File.WriteAllText(p, "#!/bin/sh\n" + inhalt + "\n");
        File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    static string Z(string zeit, string text) => $"{zeit} PC kernel: {text}\n";

    string Lauf(bool ohneBusctl = false)
    {
        File.WriteAllText(Path.Combine(_ordner, "sperren.txt"), _sperren + "\n");
        File.WriteAllText(Path.Combine(_ordner, "pm.txt"), _pm + "\n");
        File.WriteAllText(Path.Combine(_ordner, "journal.txt"), _journal);
        Attrappe("systemctl", $"echo {_masked}");
        if (!ohneBusctl)
            Attrappe("busctl", $"case \"$*\" in *CanSuspend*) echo 's \"{_kann}\"';; *ListInhibitors*) cat '{_ordner}/sperren.txt';; *GetInhibitors*) cat '{_ordner}/pm.txt';; esac");
        Attrappe("journalctl", $"cat '{_ordner}/journal.txt'");
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "system", "ruhezustand.sh"));
        psi.Environment["PATH"] = Bin + ":" + Werkzeuge;
        psi.Environment["DIAGNOSTIKER_SYSFS"] = Sys;
        psi.Environment["DIAGNOSTIKER_ETC"] = Etc;
        psi.Environment["TMPDIR"] = _ordner;
        using var p = Process.Start(psi)!;
        var aus = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return aus;
    }

    static Status Bewerten(string aus)
    {
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var s = module.Single(m => m.Id == "system.ruhezustand").Schritte.Single(x => x.Os == "linux");
        var res = new SchrittErgebnis { Ausgabe = aus, ExitCode = 0 };
        ModulAusfuehrer.Bewerten(s, res);
        return res.Status;
    }

    [Fact]
    public void Gesundes_System_ist_in_Ordnung()
    {
        _journal = Z("2026-12-20T20:00:00+01:00", "PM: suspend entry (deep)") + Z("2026-12-21T07:00:00+01:00", "PM: suspend exit");
        var aus = Lauf();
        Assert.Contains("[OK] Das System meldet: Bereitschaft (Suspend) ist möglich.", aus);
        Assert.Contains("[OK] Schlafmodus: deep (S3, klassischer Standby).", aus);
        Assert.Contains("[OK] Kein Programm verhindert zurzeit den Ruhezustand.", aus);
        Assert.Contains("1 Programme verzögern", aus);
        Assert.Contains("[OK] In den letzten 7 Tagen 1 Mal in die Bereitschaft gegangen. Zuletzt: 2026-12-20T20:00:00, Dauer 660 Minuten.", aus);
        Assert.Equal(Status.Ok, Bewerten(aus));
    }

    [Fact]
    public void Gesperrtes_Ziel_ist_ein_Fehler_mit_Abhilfe()
    {
        _masked = "masked";
        var aus = Lauf();
        Assert.Contains("[FEHLER] Der Systemdienst sleep.target ist gesperrt", aus);
        Assert.Contains("systemctl unmask", aus);
        Assert.DoesNotContain("Bereitschaft (Suspend) ist möglich", aus);
        Assert.Equal(Status.Fehler, Bewerten(aus));
    }

    [Fact]
    public void System_ohne_Bereitschaft_ist_ein_Fehler()
    {
        _kann = "no";
        Assert.Contains("[FEHLER] Das System meldet: Bereitschaft (Suspend) ist nicht möglich", Lauf());
    }

    [Fact]
    public void Ohne_busctl_entscheidet_der_Kernel()
    {
        Assert.Contains("[OK] Der Kernel bietet Bereitschaft (mem) an.", Lauf(ohneBusctl: true));
        Datei(Sys, "power/state", "freeze disk\n");
        Assert.Contains("[FEHLER] Der Kernel bietet keine Bereitschaft an", Lauf(ohneBusctl: true));
    }

    [Fact]
    public void Blockierende_Sperre_verhindert_den_Ruhezustand_und_Leerlaufsperre_nur_das_Automatische()
    {
        _sperren = "a(ssssuu) 3 \"sleep:idle\" \"Videoplayer\" \"Film läuft\" \"block\" 1000 5 " +
                   "\"idle\" \"Browser\" \"Video wird abgespielt\" \"block\" 1000 6 " +
                   "\"handle-power-key:handle-suspend-key\" \"xfce4-power-manager\" \"handles these events\" \"block\" 1000 7";
        var aus = Lauf();
        Assert.Contains("[WARNUNG] „Videoplayer“ verhindert den Ruhezustand: Film läuft", aus);
        Assert.Contains("[INFO] „Browser“ verhindert das automatische Schlafen bei Untätigkeit (Video wird abgespielt)", aus);
        Assert.DoesNotContain("xfce4-power-manager“ verhindert", aus);   // die Tasten-Verwaltung der Sitzung ist normal
        Assert.DoesNotContain("Kein Programm verhindert", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Programme_der_Energieverwaltung_der_Sitzung_werden_genannt()
    {
        _pm = "as 2 \"Firefox\" \"VLC\"";
        var aus = Lauf();
        Assert.Contains("Programme, die den Rechner wach halten wollen: Firefox, VLC.", aus);
    }

    [Fact]
    public void Wecker_Geraete_und_Weckalarm_werden_genannt()
    {
        Datei(Sys, "bus/usb/devices/1-8.1/power/wakeup", "enabled\n");
        Datei(Sys, "bus/usb/devices/1-8.1/product", "USB Receiver\n");
        Datei(Sys, "bus/usb/devices/1-8.4/power/wakeup", "disabled\n");
        Datei(Sys, "bus/usb/devices/1-8.4/product", "Bluetooth Adapter\n");
        Datei(Sys, "bus/usb/devices/usb1/power/wakeup", "enabled\n");
        Datei(Sys, "bus/usb/devices/usb1/product", "xHCI Host Controller\n");
        Datei(Sys, "class/net/eno1/device/power/wakeup", "enabled\n");
        Datei(Sys, "class/net/wlp2s0/device/power/wakeup", "disabled\n");
        Datei(Sys, "class/rtc/rtc0/wakealarm", "1798758000\n");
        var aus = Lauf();
        Assert.Contains("dürfen den Rechner aus der Bereitschaft wecken: USB USB Receiver, Netzwerkkarte eno1 (Wake-on-LAN).", aus);
        Assert.DoesNotContain("Bluetooth Adapter", aus);
        Assert.DoesNotContain("Host Controller", aus);
        Assert.Contains("[WARNUNG] Ein Weckalarm der Systemuhr ist gesetzt", aus);
        Assert.Equal(Status.Warnung, Bewerten(aus));
    }

    [Fact]
    public void Sofortiges_Aufwachen_wird_gezaehlt()
    {
        _journal = "";
        for (var i = 0; i < 4; i++)
            _journal += Z($"2026-12-2{i}T10:00:00+01:00", "PM: suspend entry (deep)") + Z($"2026-12-2{i}T10:00:20+01:00", "PM: suspend exit");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] 4 Mal ist der Rechner nach weniger als 2 Minuten wieder aufgewacht", aus);
        Assert.Contains("4 Mal in die Bereitschaft gegangen", aus);
    }

    [Fact]
    public void Einzelnes_kurzes_Aufwachen_ist_nur_eine_Information()
    {
        _journal = Z("2026-12-20T10:00:00+01:00", "PM: suspend entry (deep)") + Z("2026-12-20T10:00:20+01:00", "PM: suspend exit")
                 + Z("2026-12-20T12:00:00+01:00", "PM: suspend entry (deep)") + Z("2026-12-20T14:00:00+01:00", "PM: suspend exit");
        var aus = Lauf();
        Assert.Contains("[INFO] 1 Mal ist der Rechner nach weniger als 2 Minuten wieder aufgewacht", aus);
        Assert.DoesNotContain("[WARNUNG]", aus);
    }

    [Fact]
    public void Fehler_beim_Einschlafen_werden_gemeldet()
    {
        _journal = Z("2026-12-20T10:00:00+01:00", "PM: suspend entry (deep)")
                 + Z("2026-12-20T10:00:01+01:00", "PM: Some devices failed to suspend, or early wake event detected")
                 + Z("2026-12-20T10:00:01+01:00", "PM: suspend exit");
        var aus = Lauf();
        Assert.Contains("[WARNUNG] Im Systemprotokoll stehen 1 Meldungen zu fehlgeschlagenen oder abgebrochenen Ruhezuständen", aus);
        Assert.Contains("PM: Some devices failed to suspend", aus);
    }

    [Fact]
    public void Ohne_Ruhezustand_im_Protokoll_und_bei_fehlenden_Rechten_gibt_es_Hinweise()
    {
        _journal = "";
        Assert.Contains("kein Ruhezustand im Systemprotokoll", Lauf());
        _journal = "No journal files were opened due to insufficient permissions.\n";
        Assert.Contains("Das Systemprotokoll ist ohne Administratorrechte nicht lesbar", Lauf());
    }

    [Fact]
    public void s2idle_wird_erklaert_je_nachdem_ob_deep_moeglich_ist()
    {
        Datei(Sys, "power/mem_sleep", "[s2idle] deep\n");
        Assert.Contains("s2idle, obwohl „deep“ möglich wäre", Lauf());
        Datei(Sys, "power/mem_sleep", "[s2idle]\n");
        Assert.Contains("s2idle (Modern Standby, nur das steht zur Verfügung)", Lauf());
    }

    [Fact]
    public void Einstellungen_des_Anmeldedienstes_werden_angezeigt()
    {
        Datei(Etc, "systemd/logind.conf.d/schlafen.conf", "[Login]\nHandleLidSwitch=ignore\n#IdleAction=ignore\n");
        Assert.Contains("schlafen.conf: HandleLidSwitch=ignore", Lauf());
    }

    [Fact]
    public void Windows_Skript_ist_UTF8_mit_BOM_und_im_Manifest_eingetragen()
    {
        var dir = Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "system");
        var bytes = File.ReadAllBytes(Path.Combine(dir, "ruhezustand.ps1"));
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());   // sonst liest Windows PowerShell 5.1 die Umlaute falsch
        var (module, _) = ModulLader.Laden(ModulLader.ModulVerzeichnisFinden()!);
        var w = module.Single(m => m.Id == "system.ruhezustand").Schritte.Single(x => x.Os == "windows");
        Assert.Contains("{module}/system/ruhezustand.ps1", w.Argumente);
        Assert.True(w.Admin);
    }

    [Fact]
    public void Windows_Skript_enthaelt_keine_typografischen_Anfuehrungszeichen()
    {
        // PowerShell behandelt „ " " ‚ ' ' wie normale Anführungszeichen und bricht die Zeichenkette ab
        // (am echten Windows-Rechner aufgefallen, auf Linux nicht prüfbar).
        var text = File.ReadAllText(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "system", "ruhezustand.ps1"));
        Assert.DoesNotContain(text, c => "\u201E\u201C\u201D\u201A\u2018\u2019".Contains(c));
    }
}
