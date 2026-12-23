using System.Diagnostics;
using System.Security.Cryptography;
using Diagnostiker.Kern;

namespace Diagnostiker.Tests;

/// <summary>
/// Prüft die Reparaturvorschläge in module/boot/startfaehigkeit.sh (Vorschlagsmodus: nur Text, es wird nichts ausgeführt).
/// Datenträger sind Attrappen (lsblk, efibootmgr) und Ordner; für die GPT-Fälle sind es ECHTE Abbilddateien, die das echte sgdisk liest,
/// damit die erkannten Befunde und die vorgeschlagenen Befehle an echten Defekten stimmen.
/// </summary>
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class StartVorschlagModulTests : IDisposable
{
    const string EspTyp = "c12a7328-f81f-11d2-ba4b-00a0c93ec93b";
    const string DatenTyp = "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7";
    const string EspId = "aaaaaaaa-0000-0000-0000-000000000001";

    readonly string _ordner = Directory.CreateTempSubdirectory("startvs").FullName;
    string Bin => Path.Combine(_ordner, "bin");
    string Fs => Path.Combine(_ordner, "fs");
    readonly List<string> _zeilen = [];
    string _efibootmgr = "";

    public StartVorschlagModulTests() { Directory.CreateDirectory(Bin); Directory.CreateDirectory(Fs); }
    public void Dispose() => Directory.Delete(_ordner, true);

    void Zeile(string name, string typ, string pk = "", string fs = "", string pt = "", string pu = "", string pttype = "", string flags = "")
        => _zeilen.Add($"NAME=\"{name}\" TYPE=\"{typ}\" PKNAME=\"{pk}\" FSTYPE=\"{fs}\" LABEL=\"\" PARTTYPE=\"{pt}\" PARTFLAGS=\"{flags}\" PARTUUID=\"{pu}\" SIZE=\"100G\" MODEL=\"Testplatte\" TRAN=\"sata\" PTTYPE=\"{pttype}\"");

    void Datei(string relativ, string inhalt = "x")
    {
        var pfad = Path.Combine(Fs, relativ);
        Directory.CreateDirectory(Path.GetDirectoryName(pfad)!);
        File.WriteAllText(pfad, inhalt);
    }

    void Attrappe(string name, string inhalt)
    {
        var pfad = Path.Combine(Bin, name);
        File.WriteAllText(pfad, "#!/bin/sh\n" + inhalt + "\n");
        File.SetUnixFileMode(pfad, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    void GesundesWindows(string platte = "/dev/sda")
    {
        var n = platte.EndsWith("img") ? platte : platte;
        Zeile(n, "disk", pttype: "gpt");
        Zeile("/dev/sda1", "part", n, "vfat", EspTyp, EspId);
        Zeile("/dev/sda2", "part", n, "ntfs", DatenTyp, "aaaaaaaa-0000-0000-0000-000000000002");
        Datei("sda1/EFI/Microsoft/Boot/bootmgfw.efi"); Datei("sda1/EFI/Microsoft/Boot/BCD");
        Datei("sda2/Windows/System32/ntoskrnl.exe"); Datei("sda2/Windows/System32/winload.efi"); Datei("sda2/Windows/System32/config/SYSTEM");
        _efibootmgr = $"BootCurrent: 0001\nBootOrder: 0001\nBoot0001* Windows Boot Manager\tHD(1,GPT,{EspId},0x800,0x32000)/File(\\EFI\\Microsoft\\Boot\\bootmgfw.efi)";
    }

    void GesundesLinux()
    {
        Zeile("/dev/sda", "disk", pttype: "gpt");
        Zeile("/dev/sda1", "part", "/dev/sda", "vfat", EspTyp, EspId);
        Zeile("/dev/sda2", "part", "/dev/sda", "ext4", DatenTyp, "aaaaaaaa-0000-0000-0000-000000000002");
        Datei("sda1/EFI/ubuntu/shimx64.efi");
        Datei("sda2/etc/os-release", "PRETTY_NAME=\"Testlinux\"\n"); Datei("sda2/etc/fstab", "# leer\n");
        Datei("sda2/boot/vmlinuz-1"); Datei("sda2/boot/initrd.img-1"); Datei("sda2/boot/grub/grub.cfg");
        _efibootmgr = $"BootOrder: 0001\nBoot0001* ubuntu\tHD(1,GPT,{EspId},0x800,0x32000)/File(\\EFI\\ubuntu\\shimx64.efi)";
    }

    string Lauf(string modus = "UEFI", bool echtesSgdisk = false)
    {
        File.WriteAllText(Path.Combine(_ordner, "lsblk.txt"), string.Join('\n', _zeilen) + "\n");
        File.WriteAllText(Path.Combine(_ordner, "efi.txt"), _efibootmgr + "\n");
        Attrappe("lsblk", $"cat '{_ordner}/lsblk.txt'");
        Attrappe("efibootmgr", $"cat '{_ordner}/efi.txt'");
        Attrappe("blkid", "exit 0");
        if (!echtesSgdisk) Attrappe("sgdisk", "echo 'No problems found. 0 free sectors available.'");
        else File.CreateSymbolicLink(Path.Combine(Bin, "sgdisk"), "/usr/sbin/sgdisk");
        Attrappe("fsck.fat", "exit 0");
        Attrappe("ntfsinfo", "echo 'Volume Flags: 0x0000'");
        Attrappe("dumpe2fs", "echo 'Filesystem state: clean'");
        var psi = new ProcessStartInfo("sh") { RedirectStandardOutput = true, UseShellExecute = false };
        psi.ArgumentList.Add(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "boot", "startfaehigkeit.sh"));
        psi.Environment["PATH"] = Bin + ":/usr/bin:/bin";
        psi.Environment["DIAGNOSTIKER_EINHAENGEN"] = Fs;
        psi.Environment["DIAGNOSTIKER_MODUS"] = modus;
        using var p = Process.Start(psi)!;
        var aus = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return aus;
    }

    // ---------- echte GPT-Abbilder ----------
    static string Sgdisk(params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/sbin/sgdisk") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var aus = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit();
        return aus;
    }

    string Abbild(string name = "gpt.img")
    {
        Assert.True(File.Exists("/usr/sbin/sgdisk"), "Für diese Tests muss sgdisk (Paket gdisk) installiert sein.");
        var pfad = Path.Combine(_ordner, name);
        using (var f = File.Create(pfad)) f.SetLength(64L * 1024 * 1024);
        Sgdisk("-n1:2048:+10M", "-n2:0:+20M", pfad);
        return pfad;
    }

    static void Nullen(string pfad, long sektor, int anzahl)
    {
        using var f = new FileStream(pfad, FileMode.Open, FileAccess.Write);
        f.Seek(sektor * 512, SeekOrigin.Begin);
        f.Write(new byte[512 * anzahl]);
    }

    static string Pruefsumme(string pfad) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pfad)));

    // ---------- Tests ----------
    [Fact]
    public void Gesundes_System_bekommt_keine_Vorschlaege()
    {
        GesundesWindows();
        var aus = Lauf();
        Assert.DoesNotContain("Vorschlag", aus);
        Assert.Contains("[OK] Auf /dev/sda sieht alles startfähig aus", aus);
    }

    [Fact]
    public void Fehlende_BCD_ergibt_bcdboot_Vorschlag_und_Sicherungshinweis_ohne_Ausfuehrung()
    {
        GesundesWindows();
        File.Delete(Path.Combine(Fs, "sda1/EFI/Microsoft/Boot/BCD"));
        var aus = Lauf();
        Assert.Contains("[FEHLER]", aus);
        Assert.Contains("Befehl: bcdboot C:\\Windows /s S: /f UEFI", aus);
        Assert.Contains("Befehl: sgdisk --backup=<Sicherungsordner>/gpt-sicherung.bin /dev/sda", aus);
        Assert.Contains("Befehl: dd if=/dev/sda of=<Sicherungsordner>/erste-mib.img bs=1M count=1", aus);
        Assert.Contains("Es wurde nichts ausgeführt", aus);
    }

    [Fact]
    public void BitLocker_und_LUKS_werden_im_Sicherungsblock_erwaehnt()
    {
        GesundesWindows();
        File.Delete(Path.Combine(Fs, "sda1/EFI/Microsoft/Boot/BCD"));
        Zeile("/dev/sda3", "part", "/dev/sda", "BitLocker", DatenTyp, "aaaaaaaa-0000-0000-0000-000000000003");
        Zeile("/dev/sda4", "part", "/dev/sda", "crypto_LUKS", DatenTyp, "aaaaaaaa-0000-0000-0000-000000000004");
        var aus = Lauf();
        Assert.Contains("Wiederherstellungsschlüssel bereithalten", aus);
        Assert.Contains("luksHeaderBackup", aus);
    }

    [Fact]
    public void Kernel_fehlt_ergibt_chroot_Vorschlag_mit_EFI_Partition()
    {
        GesundesLinux();
        File.Delete(Path.Combine(Fs, "sda2/boot/vmlinuz-1"));
        var aus = Lauf();
        Assert.Contains("[FEHLER]", aus);
        Assert.Contains("Befehl: mount /dev/sda2 /mnt", aus);
        Assert.Contains("Befehl: mount /dev/sda1 /mnt/boot/efi", aus);
        Assert.Contains("Befehl: chroot /mnt apt install --reinstall linux-image-generic", aus);
        Assert.Contains("Befehl: umount -R /mnt", aus);
    }

    [Fact]
    public void Fehlendes_initramfs_und_fehlende_GRUB_Konfiguration_haben_Vorschlaege()
    {
        GesundesLinux();
        File.Delete(Path.Combine(Fs, "sda2/boot/initrd.img-1"));
        File.Delete(Path.Combine(Fs, "sda2/boot/grub/grub.cfg"));
        var aus = Lauf();
        Assert.Contains("chroot /mnt update-initramfs -c -k all", aus);
        Assert.Contains("chroot /mnt update-grub", aus);
    }

    [Fact]
    public void Leere_EFI_Partition_bei_Linux_ergibt_grub_install_Vorschlag()
    {
        GesundesLinux();
        Directory.Delete(Path.Combine(Fs, "sda1/EFI"), true);
        Directory.CreateDirectory(Path.Combine(Fs, "sda1"));
        var aus = Lauf();
        Assert.Contains("ist leer", aus);
        Assert.Contains("chroot /mnt grub-install --target=x86_64-efi --efi-directory=/boot/efi", aus);
    }

    [Fact]
    public void Leere_EFI_Partition_ohne_System_sagt_ehrlich_dass_nichts_vorgeschlagen_werden_kann()
    {
        Zeile("/dev/sda", "disk", pttype: "gpt");
        Zeile("/dev/sda1", "part", "/dev/sda", "vfat", EspTyp, EspId);
        Directory.CreateDirectory(Path.Combine(Fs, "sda1"));
        var aus = Lauf();
        Assert.Contains("ist leer", aus);
        Assert.DoesNotContain("bcdboot", aus);
        Assert.DoesNotContain("grub-install", aus);
    }

    [Fact]
    public void Fstab_mit_fehlendem_Laufwerk_ergibt_Vorschlag_ohne_Ausfuehrung()
    {
        GesundesLinux();
        Datei("sda2/etc/fstab", "UUID=nicht-da / ext4 defaults 0 1\n");
        var aus = Lauf();
        Assert.Contains("Vorschlag (Beta, wird NICHT ausgeführt): In der fstab des Systems auf /dev/sda2", aus);
        Assert.Contains("Befehl: blkid", aus);
    }

    [Fact]
    public void Toter_Boot_Menue_Eintrag_ergibt_efibootmgr_Vorschlag_ohne_Sicherungshinweis()
    {
        GesundesWindows();
        _efibootmgr += "\nBoot0002* Altes System\tHD(1,GPT,bbbbbbbb-0000-0000-0000-00000000ffff,0x800,0x32000)/File(\\EFI\\x.efi)";
        var aus = Lauf();
        Assert.Contains("Befehl: efibootmgr -b 0002 -B", aus);
        Assert.DoesNotContain("efibootmgr -b 0001 -B", aus);
        Assert.DoesNotContain("VOR jeder Reparatur", aus);
    }

    [Fact]
    public void Fehlende_Firmware_Eintraege_ergeben_Vorschlag_den_Windows_Eintrag_neu_anzulegen()
    {
        GesundesWindows();
        _efibootmgr = "BootOrder: \n";
        var aus = Lauf();
        Assert.Contains("efibootmgr -c -d /dev/", aus);
        Assert.Contains("Windows Boot Manager", aus);
        Assert.Contains("bootmgfw.efi", aus);
    }

    [Fact]
    public void Falscher_Startmodus_ist_ein_Hinweis_zum_Umstellen_ohne_Sicherungsblock()
    {
        GesundesWindows();
        var aus = Lauf("BIOS");
        Assert.Contains("Nichts reparieren, sondern den Rechner im UEFI-Modus starten", aus);
        Assert.DoesNotContain("VOR jeder Reparatur", aus);
    }

    [Fact]
    public void Fehlende_Windows_Systemdateien_verweisen_auf_die_Reparaturumgebung()
    {
        GesundesWindows();
        File.Delete(Path.Combine(Fs, "sda2/Windows/System32/ntoskrnl.exe"));
        var aus = Lauf();
        Assert.Contains("sfc /scannow /offbootdir=C:\\ /offwindir=C:\\Windows", aus);
        Assert.Contains("DISM /Image:C:\\ /Cleanup-Image /RestoreHealth", aus);
    }

    [Fact]
    public void Defekter_GPT_Hauptkopf_wird_mit_dem_echten_sgdisk_erkannt_und_der_Vorschlag_heilt_ihn()
    {
        var img = Abbild();
        Nullen(img, 1, 1);                       // Hauptkopf zerstören
        Assert.Contains("Main header: ERROR", Sgdisk("-v", img));
        GesundesWindows(img);
        var vorher = Pruefsumme(img);
        var aus = Lauf(echtesSgdisk: true);
        Assert.Contains("GPT", aus);
        Assert.Contains("ist beschädigt", aus);
        Assert.Contains("Haupt-Kopfdaten", aus);
        Assert.Contains($"Befehl: sgdisk -e {img}", aus);
        Assert.Equal(vorher, Pruefsumme(img));    // der Vorschlagsmodus hat nichts geschrieben
        // Der Vorschlag selbst, an einer Kopie ausprobiert, heilt das Abbild wirklich.
        var kopie = img + ".kopie"; File.Copy(img, kopie);
        Sgdisk("-e", kopie);
        var danach = Sgdisk("-v", kopie);
        Assert.DoesNotContain("ERROR", danach);
        Assert.Contains("No problems found", danach);
    }

    [Fact]
    public void Defekte_GPT_Sicherungskopie_wird_erkannt_und_der_Vorschlag_heilt_sie()
    {
        var img = Abbild();
        Nullen(img, 131071, 1);                  // Sicherungs-Kopfdaten am Plattenende zerstören
        GesundesWindows(img);
        var aus = Lauf(echtesSgdisk: true);
        Assert.Contains("Sicherungs-Kopfdaten", aus);
        Assert.Contains($"Befehl: sgdisk -e {img}", aus);
        var kopie = img + ".kopie"; File.Copy(img, kopie);
        Sgdisk("-e", kopie);
        Assert.DoesNotContain("ERROR", Sgdisk("-v", kopie));
    }

    [Fact]
    public void Defekte_Haupt_Partitionstabelle_wird_erkannt_und_der_Vorschlag_heilt_sie()
    {
        var img = Abbild();
        Nullen(img, 2, 32);                      // Haupt-Partitionstabelle zerstören
        GesundesWindows(img);
        var aus = Lauf(echtesSgdisk: true);
        Assert.Contains("Haupt-Partitionstabelle", aus);
        Assert.Contains($"Befehl: sgdisk -e {img}", aus);
        var kopie = img + ".kopie"; File.Copy(img, kopie);
        Sgdisk("-e", kopie);
        Assert.DoesNotContain("ERROR", Sgdisk("-v", kopie));
    }

    [Fact]
    public void Sicherungskopie_nicht_am_Plattenende_ergibt_sgdisk_e()
    {
        var img = Abbild();
        using (var f = new FileStream(img, FileMode.Open, FileAccess.Write)) f.SetLength(128L * 1024 * 1024);   // Platte „geklont“ auf größere
        GesundesWindows(img);
        var aus = Lauf(echtesSgdisk: true);
        Assert.Contains("nicht am Plattenende", aus);
        Assert.Contains($"Befehl: sgdisk -e {img}", aus);
    }

    [Fact]
    public void Beide_GPT_Kopien_zerstoert_ergibt_TestDisk_statt_eines_Reparaturbefehls()
    {
        var img = Abbild();
        Nullen(img, 1, 1); Nullen(img, 131071, 1);
        GesundesWindows(img);
        var aus = Lauf(echtesSgdisk: true);
        Assert.Contains($"Befehl: testdisk {img}", aus);
        Assert.DoesNotContain($"sgdisk -e {img}", aus);
    }

    [Fact]
    public void Der_Vorschlagsmodus_ist_nur_Text_im_Skript_steht_keine_ausgefuehrte_Reparatur()
    {
        // Das Skript darf nur lesen: keine Schreibbefehle außerhalb von Ausgabetext (echo, vorschlag, befehl, info, warn, fehl).
        var text = File.ReadAllLines(Path.Combine(ModulLader.ModulVerzeichnisFinden()!, "boot", "startfaehigkeit.sh"));
        foreach (var z in text)
        {
            var t = z.Trim();
            if (t.StartsWith('#')) continue;
            if (t.StartsWith("vorschlag") || t.StartsWith("befehl") || t.StartsWith("info ") || t.StartsWith("warn ") || t.StartsWith("fehl ")) continue;
            Assert.DoesNotMatch(@"(^|[;&|{(]\s*)(mkfs\S*|sgdisk\s+(-e|-b|--backup|-l|--load)|sfdisk\s+(--activate|-A)|efibootmgr\s+(-c|-B|-b)|grub-install|bcdboot|e2fsck|fsck\.fat\s+-a|ntfsfix|dd\s+of=)", t);
        }
    }
}
