# Ruhezustand unter Windows: Ist Standby verfügbar, wer hält den Rechner wach, was darf ihn wecken? (nur lesend)
# Ausgabe: Zeilen mit [OK], [INFO], [WARNUNG] oder [FEHLER]; die Regeln des Manifests werten diese Marken aus.
# Datei mit BOM (UTF-8): Windows PowerShell 5.1 liest sie sonst als ANSI und verstümmelt die Umlaute.
# Hinweis: powercfg gibt seine Texte in der Sprache des Systems aus. Ausgewertet werden deshalb nur Merkmale, die in allen Sprachen gleich sind
# (Zustandskürzel wie (S3), Markierungen [PROCESS]/[SERVICE]/[DRIVER], die Reihenfolge der Abschnitte); alles andere wird nur angezeigt.
$ErrorActionPreference = 'Continue'

# powercfg schreibt in der OEM-Codepage der Konsole; erst alles einlesen, danach mit UTF-8 ausgeben.
$oem = [Text.Encoding]::GetEncoding([Globalization.CultureInfo]::CurrentCulture.TextInfo.OEMCodePage)
[Console]::OutputEncoding = $oem
$a = @(& powercfg.exe /a 2>&1 | ForEach-Object { "$_" }); $aExit = $LASTEXITCODE
$req = @(& powercfg.exe /requests 2>&1 | ForEach-Object { "$_" }); $reqExit = $LASTEXITCODE
$last = @(& powercfg.exe /lastwake 2>&1 | ForEach-Object { "$_" }); $lastExit = $LASTEXITCODE
$timer = @(& powercfg.exe /waketimers 2>&1 | ForEach-Object { "$_" }); $timerExit = $LASTEXITCODE
$armed = @(& powercfg.exe /devicequery wake_armed 2>&1 | ForEach-Object { "$_" }); $armedExit = $LASTEXITCODE
[Console]::OutputEncoding = [Text.Encoding]::UTF8

function Kurz([string]$s) { if ($s.Length -gt 160) { $s.Substring(0, 160) + '…' } else { $s } }
function TimerQuelle([string]$zeile) {
    # Zeile lautet z. B. "Der von [PROCESS] \Device\...\app.exe gesetzte Zeitgeber läuft um ... ab." (Wortlaut je Sprache anders):
    # ab dem Tag bis zur Dateiendung ausschneiden, sonst ab dem Tag bis zum nächsten Leerzeichen
    if ($zeile -match '(\[(?:PROCESS|SERVICE|DRIVER|LEGACY KERNEL CALLER)\]\s+.+?\.(?:exe|sys|dll))') { return $Matches[1] }
    if ($zeile -match '(\[(?:PROCESS|SERVICE|DRIVER|LEGACY KERNEL CALLER)\]\s+\S+)') { return $Matches[1] }
    return $zeile
}
function Programmname([string]$zeile) {
    # "[PROCESS] \Device\HarddiskVolume3\Users\Name\app\chrome.exe" -> "chrome.exe" (Pfade können den Benutzernamen enthalten)
    $t = ($zeile -replace '^\s*\[[A-Z ]+\]\s*', '').Trim()
    if ($t -match '[\\/]') { $t = Split-Path -Leaf $t }
    Kurz $t
}

# ---- 1. Welche Schlafzustände gibt es? (powercfg /a) ----------------------------------------------------------------------
if ($aExit -ne 0 -or $a.Count -eq 0) {
    '[INFO] powercfg /a lieferte kein Ergebnis: Die verfügbaren Schlafzustände ließen sich nicht feststellen.'
} else {
    $verfuegbar = New-Object System.Collections.Generic.List[string]
    $fehlend = New-Object System.Collections.Generic.List[string]
    $gruppe = ''
    $letzterFehlender = $null
    foreach ($z in $a) {
        if ($z -match '^\S.*:\s*$') {
            # Überschrift: "… sind verfügbar:" oder "… sind nicht verfügbar:" (sprachabhängig; die Verneinung wird an gängigen Wörtern erkannt)
            $gruppe = if ($z -match '(?i)\b(nicht|not|niet|pas|non|no|nicht|ei|inte|ikke)\b') { 'nein' } else { 'ja' }
        } elseif ($z -match '^\s{2,6}\S' -and $z -notmatch '^\s{7,}') {
            if ($gruppe -eq 'ja') { $verfuegbar.Add($z.Trim()) }
            elseif ($gruppe -eq 'nein') { $letzterFehlender = $z.Trim(); $fehlend.Add($letzterFehlender) }
        }
    }
    $hatS3 = @($verfuegbar | Where-Object { $_ -match '\(S3\)' }).Count -gt 0
    $hatModern = @($verfuegbar | Where-Object { $_ -match '\(S0' }).Count -gt 0
    if ($hatS3) { '[OK] Klassischer Standby (S3) ist verfügbar.' }
    elseif ($hatModern) { "[INFO] Der Rechner nutzt 'Modernen Standby' (S0, wie ein Smartphone): Er verbraucht im Schlaf mehr Strom und wacht bei Netzwerk- und Gerätereignissen leichter auf." }
    elseif ($verfuegbar.Count -eq 0) { '[WARNUNG] Windows meldet keinen verfügbaren Standby: Der Rechner kann nicht in die Bereitschaft gehen (Firmware, Treiber oder eine Funktion wie Hyper-V verhindert es). Die Gründe stehen unten.' }
    else { '[INFO] Verfügbar: ' + ($verfuegbar -join ', ') + '.' }
    if ($verfuegbar.Count -gt 0) { '[INFO] Verfügbare Schlafzustände laut Windows: ' + ($verfuegbar -join ', ') + '.' }
    if ($fehlend.Count -gt 0) { '[INFO] Nicht verfügbar: ' + (Kurz ($fehlend -join ', ')) + ' (S1 und S2 gibt es auf heutigen Rechnern meist nicht, das ist normal).' }
    if ($verfuegbar.Count -eq 0) { $a | Where-Object { $_.Trim() } | ForEach-Object { '[INFO] ' + (Kurz $_.Trim()) } }
}

# ---- 2. Wer hält den Rechner wach? (powercfg /requests, braucht Administratorrechte) --------------------------------------------
if ($reqExit -ne 0 -or ($req -join ' ') -match '(?i)(administrator|administratorrechte|zugriff|access)') {
    '[INFO] Wer den Rechner wach hält, ist nur mit Administratorrechten lesbar (powercfg /requests): Das Prüfprogramm als Administrator starten.'
} else {
    # Abschnitte in fester Reihenfolge: 0 Anzeige, 1 System, 2 Abwesenheitsmodus, 3 Ausführung (die Überschriften sind übersetzt, die Reihenfolge nicht)
    $abschnitt = -1
    $gefunden = 0
    foreach ($z in $req) {
        if ($z -match '^[^\s\[][^:]*:\s*$') { $abschnitt++; continue }
        if ($z -match '^\s*\[(PROCESS|SERVICE|DRIVER|LEGACY KERNEL CALLER)\]') {
            $name = Programmname $z
            switch ($abschnitt) {
                1 { "[WARNUNG] '$name' verhindert den Ruhezustand (Systemanforderung)."; $gefunden++ }
                3 { "[WARNUNG] '$name' verhindert den Ruhezustand (Programm läuft im Hintergrund weiter)."; $gefunden++ }
                0 { "[INFO] '$name' hält den Bildschirm an (verhindert nur das Abschalten des Bildschirms)."; $gefunden++ }
                2 { "[INFO] '$name' verlangt den Abwesenheitsmodus (Rechner scheint aus, läuft aber weiter)."; $gefunden++ }
            }
        }
    }
    if ($gefunden -eq 0) { '[OK] Kein Programm und kein Treiber verhindert zurzeit den Ruhezustand.' }
}

# ---- 3. Weck-Timer -------------------------------------------------------------------------------------------------------------
if ($timerExit -ne 0 -or ($timer -join ' ') -match '(?i)(administrator|administratorrechte|zugriff|access)') {
    '[INFO] Weck-Timer sind nur mit Administratorrechten lesbar (powercfg /waketimers).'
} else {
    $t = @($timer | Where-Object { $_ -match '\[(PROCESS|SERVICE|DRIVER)\]' })
    if ($t.Count -gt 0) {
        foreach ($z in $t) { ("[WARNUNG] Ein Weck-Timer von '" + (Programmname (TimerQuelle $z)) + "' weckt den Rechner zu einer festgelegten Zeit (Aufgabe, Update oder Wartung).") }
    } else {
        '[OK] Es ist kein Weck-Timer gesetzt.'
    }
}

# ---- 4. Was darf wecken, und was hat zuletzt geweckt? --------------------------------------------------------------------------
if ($armedExit -eq 0) {
    $geraete = @($armed | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    if ($geraete.Count -eq 0 -or ($geraete.Count -eq 1 -and $geraete[0] -match '(?i)^(none|keine|aucun|geen|ninguno|nessuno)')) {
        '[INFO] Kein Gerät ist als Wecker freigegeben.'
    } else {
        '[INFO] Diese Geräte dürfen den Rechner wecken: ' + (Kurz ($geraete -join ', ')) + '. Wacht der Rechner von selbst auf, ein verdächtiges Gerät zum Test im Geräte-Manager (Energieverwaltung) abschalten. Maus und Tastatur sollen meist wecken dürfen.'
    }
}
if ($lastExit -eq 0) {
    $l = @($last | ForEach-Object { $_.Trim() } | Where-Object { $_ })
    # Ohne Verlauf steht nur eine Zeile mit der Anzahl 0 da ("... - 0"): dann nichts melden
    if ($l.Count -eq 1 -and $l[0] -match '\s-\s0$') { $l = @() }
    if ($l.Count -gt 0) { '[INFO] Letztes Aufwachen laut Windows: ' + (Kurz ($l -join ' | ')) }
}
