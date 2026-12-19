@echo off
rem BullDeck installieren oder aktualisieren.
rem Legt neben dieser Datei den Ordner "BullDeck" an, laedt die neueste Version von GitHub
rem und startet sie. Optional werden alle BullDeck-Plugins von GitHub mitgeladen.
rem Bei erneutem Start wird aktualisiert; config.json, Plugins, Icons und Einstellungen bleiben erhalten.
setlocal
set "BD_BASE=%~dp0"
set "BD_SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s = [IO.File]::ReadAllText($env:BD_SELF, [Text.Encoding]::UTF8); $i = $s.IndexOf('#' + 'POWERSHELL'); Invoke-Expression $s.Substring($i)"
set "RC=%ERRORLEVEL%"
if not "%RC%"=="0" (
  echo.
  echo Die Installation ist nicht vollstaendig gelungen. Details stehen oben.
  pause
)
exit /b %RC%

#POWERSHELL
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Fortschrittsbalken bremst Downloads in Windows PowerShell stark
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Owner   = 'bullworks-at'
$AppRepo = 'bulldeck'
$Asset   = 'BullDeck-win-x64.zip'
$Base    = $env:BD_BASE.TrimEnd('\')
$Dir     = Join-Path $Base 'BullDeck'
$Plugins = Join-Path $Dir 'plugins'
$Temp    = Join-Path ([IO.Path]::GetTempPath()) ('BullDeck-Installer-' + [Guid]::NewGuid().ToString('N'))
$Headers = @{ 'User-Agent' = 'BullDeck-Installer'; 'Accept' = 'application/vnd.github+json' }

function Info($t)  { Write-Host $t }
function Ok($t)    { Write-Host $t -ForegroundColor Green }
function Warn($t)  { Write-Host $t -ForegroundColor Yellow }

function Ask($question) {
    while ($true) {
        $a = Read-Host "$question (J/N)"
        if ($a -match '^[JjYy]') { return $true }
        if ($a -match '^[Nn]') { return $false }
    }
}

# GitHub-Abfrage. 404 = gibt es nicht (null). Zu viele Abfragen = verständliche Meldung.
function GitHub($path) {
    try { return Invoke-RestMethod -Uri "https://api.github.com/$path" -Headers $Headers }
    catch {
        $code = 0
        if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode }
        if ($code -eq 404) { return $null }
        if ($code -eq 403 -or $code -eq 429) {
            throw 'GitHub meldet zu viele Anfragen von diesem Anschluss (ohne Anmeldung sind 60 pro Stunde erlaubt). Bitte in einer Stunde nochmal starten.'
        }
        throw "GitHub nicht erreichbar: $($_.Exception.Message)"
    }
}

function Download($url, $file) {
    if (-not $url.StartsWith("https://github.com/$Owner/", [StringComparison]::OrdinalIgnoreCase)) { throw "Unerwartete Download-Adresse: $url" }
    Invoke-WebRequest -Uri $url -OutFile $file -Headers @{ 'User-Agent' = 'BullDeck-Installer' } -UseBasicParsing
}

# Laufende BullDeck-Teile aus dem Zielordner beenden (Oberfläche, Hintergrundprogramm, Plugins),
# sonst sind Dateien gesperrt.
function StopBullDeck {
    $procs = Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($Dir + '\', [StringComparison]::OrdinalIgnoreCase) }
    if ($procs) {
        Info 'Beende laufendes BullDeck ...'
        $procs | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep -Seconds 2
    }
}

function HasDotnet10 {
    try { $list = & dotnet --list-runtimes 2>$null } catch { return $false }
    foreach ($line in $list) {
        if ($line -match '^Microsoft\.NETCore\.App (\d+)\.' -and [int]$Matches[1] -ge 10) { return $true }
    }
    return $false
}

try {
    New-Item -ItemType Directory -Force -Path $Temp | Out-Null
    Info ''
    Info '=== BullDeck installieren / aktualisieren ==='
    Info "Zielordner: $Dir"
    Info ''

    # ---------------------------------------------------------------- BullDeck
    $rel = GitHub "repos/$Owner/$AppRepo/releases/latest"
    if (-not $rel) { throw "Auf GitHub gibt es noch keine veröffentlichte Version von BullDeck ($Owner/$AppRepo)." }
    $a = $rel.assets | Where-Object { $_.name -eq $Asset } | Select-Object -First 1
    if (-not $a) { throw "Im neuesten Release ($($rel.tag_name)) fehlt die Datei $Asset." }

    $update = Test-Path (Join-Path $Dir 'BullDeck.exe')
    StopBullDeck
    Info "Lade BullDeck $($rel.tag_name) ..."
    $zip = Join-Path $Temp $Asset
    Download $a.browser_download_url $zip
    $unpack = Join-Path $Temp 'app'
    Expand-Archive -LiteralPath $zip -DestinationPath $unpack -Force
    New-Item -ItemType Directory -Force -Path $Dir | Out-Null
    # Eigene Daten nie überschreiben: config.json, Sicherungen, plugins, icons, bulldeck-data, adb.
    # Falls ein Paket so etwas doch enthält, wird es übersprungen.
    $keep = @('config.json', 'plugins', 'icons', 'bulldeck-data', 'adb')
    $cfg = Join-Path $Dir 'config.json'
    if (Test-Path $cfg) {
        Copy-Item $cfg (Join-Path $Dir ('config-sicherung-vor-update-' + (Get-Date -Format 'yyyy-MM-dd-HHmmss') + '.json'))
        Info 'Vorhandene Konfiguration bleibt erhalten (Sicherung angelegt).'
    }
    foreach ($item in Get-ChildItem -LiteralPath $unpack -Force) {
        if ($keep -contains $item.Name -or $item.Name -like 'config-sicherung-*') { continue }
        Copy-Item -LiteralPath $item.FullName -Destination $Dir -Recurse -Force
    }
    # Portabel: Daten (config.json, plugins, icons, bulldeck-data) bleiben in diesem Ordner statt in %LocalAppData%\BullDeck
    $portable = Join-Path $Dir 'portable.txt'
    if (-not (Test-Path $portable)) {
        Set-Content -LiteralPath $portable -Encoding UTF8 -Value 'BullDeck läuft portabel: Daten liegen in diesem Ordner. Datei löschen = Daten in %LocalAppData%\BullDeck (nur wenn hier keine config.json liegt).'
    }
    if ($update) { Ok "BullDeck auf $($rel.tag_name) aktualisiert." } else { Ok "BullDeck $($rel.tag_name) installiert." }

    # ---------------------------------------------------------------- Plugins
    Info ''
    if (Ask 'Alle BullDeck-Plugins von GitHub herunterladen bzw. aktualisieren?') {
        $repos = GitHub "users/$Owner/repos?per_page=100&type=owner"
        $candidates = @($repos | Where-Object { $_.name -like 'BullDeck-*' -and -not $_.archived } | Sort-Object name)
        if ($candidates.Count -eq 0) { Warn 'Keine Plugin-Repos gefunden.' }
        New-Item -ItemType Directory -Force -Path $Plugins | Out-Null
        foreach ($r in $candidates) {
            $prel = GitHub "repos/$Owner/$($r.name)/releases/latest"
            $pa = $null
            if ($prel) {
                $pa = $prel.assets | Where-Object { $_.name -like '*.streamDeckPlugin' } | Select-Object -First 1
                if (-not $pa) { $pa = $prel.assets | Where-Object { $_.name -like '*.zip' } | Select-Object -First 1 }
            }
            if (-not $pa) { Warn "  $($r.name): kein Release mit Plugin-Datei – übersprungen"; continue }
            try {
                $pfile = Join-Path $Temp ($r.name + '.zip')
                Download $pa.browser_download_url $pfile
                $pdir = Join-Path $Temp ('p-' + $r.name)
                Expand-Archive -LiteralPath $pfile -DestinationPath $pdir -Force
                # Ein Plugin ist ein Ordner „*.sdPlugin“ mit manifest.json (im Paket oben oder eine Ebene tiefer)
                $found = @(Get-ChildItem -LiteralPath $pdir -Directory -Recurse -Depth 1 | Where-Object { $_.Name -like '*.sdPlugin' -and (Test-Path (Join-Path $_.FullName 'manifest.json')) })
                if ($found.Count -eq 0) { Warn "  $($r.name): im Paket ist kein .sdPlugin-Ordner – übersprungen"; continue }
                foreach ($f in $found) {
                    $target = Join-Path $Plugins $f.Name
                    if (Test-Path $target) { Remove-Item -LiteralPath $target -Recurse -Force }
                    Move-Item -LiteralPath $f.FullName -Destination $target
                }
                Ok "  $($r.name) $($prel.tag_name)"
            }
            catch { Warn "  $($r.name): $($_.Exception.Message)" }
        }
    }

    # ---------------------------------------------------------------- ADB (Tablets am USB-Kabel)
    $adbDir = Join-Path $Dir 'adb'
    Info ''
    if (-not (Test-Path (Join-Path $adbDir 'adb.exe')) -and (Ask 'Android-Tablets per USB-Kabel als Deck nutzen? Dafür wird ADB von Google geladen')) {
        try {
            $pt = Join-Path $Temp 'platform-tools.zip'
            Invoke-WebRequest -Uri 'https://dl.google.com/android/repository/platform-tools-latest-windows.zip' -OutFile $pt -UseBasicParsing
            $ptDir = Join-Path $Temp 'pt'
            Expand-Archive -LiteralPath $pt -DestinationPath $ptDir -Force
            New-Item -ItemType Directory -Force -Path $adbDir | Out-Null
            foreach ($f in 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'NOTICE.txt') {
                Copy-Item (Join-Path $ptDir ('platform-tools\' + $f)) $adbDir -Force
            }
            Ok 'ADB geladen.'
        }
        catch { Warn "ADB konnte nicht geladen werden: $($_.Exception.Message). Tablets gehen dann nur über Bluetooth." }
    }

    # ---------------------------------------------------------------- .NET
    Info ''
    if (-not (HasDotnet10)) {
        Warn 'BullDeck braucht die .NET-Laufzeit 10 (oder neuer). Sie ist nicht installiert.'
        $installed = $false
        if ((Get-Command winget -ErrorAction SilentlyContinue) -and (Ask '.NET 10 jetzt mit winget installieren?')) {
            & winget install --id Microsoft.DotNet.Runtime.10 -e --accept-source-agreements --accept-package-agreements
            $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
            $installed = HasDotnet10
        }
        if (-not $installed) {
            Warn 'Bitte die „.NET Runtime 10“ (x64) installieren und dann BullDeck starten. Die Download-Seite wird geöffnet.'
            Start-Process 'https://dotnet.microsoft.com/download/dotnet/10.0'
            exit 1
        }
    }

    # ---------------------------------------------------------------- Verknüpfung
    $desktop = [Environment]::GetFolderPath('Desktop')
    $lnk = Join-Path $desktop 'BullDeck.lnk'
    if (-not (Test-Path $lnk) -and (Ask 'Verknüpfung auf dem Desktop anlegen?')) {
        $sh = New-Object -ComObject WScript.Shell
        $s = $sh.CreateShortcut($lnk)
        $s.TargetPath = Join-Path $Dir 'BullDeck.exe'
        $s.WorkingDirectory = $Dir
        $s.Save()
        Ok 'Verknüpfung angelegt.'
    }

    # ---------------------------------------------------------------- Starten
    # Die Original-Software „fifine Control Deck“ darf nicht gleichzeitig laufen
    $fifine = Get-Process | Where-Object { $_.ProcessName -like 'fifine*' }
    if ($fifine) { Info 'Beende „fifine Control Deck“ ...'; $fifine | Stop-Process -Force -ErrorAction SilentlyContinue; Start-Sleep -Seconds 1 }
    Info ''
    Ok 'Fertig. BullDeck wird gestartet ...'
    Start-Process -FilePath (Join-Path $Dir 'BullDeck.exe') -WorkingDirectory $Dir
    Start-Sleep -Seconds 2
    exit 0
}
catch {
    Write-Host ''
    Write-Host "Fehler: $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
finally {
    if (Test-Path $Temp) { Remove-Item -LiteralPath $Temp -Recurse -Force -ErrorAction SilentlyContinue }
}
