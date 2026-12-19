# Hilfsskript von BullDeck-Setup.exe (wird vom Setup in einen temporären Ordner entpackt und ausgeführt).
# Richtet BullDeck ohne Admin-Rechte ein:
#   1. laufendes BullDeck beenden
#   2. heruntergeladenes BullDeck-win-x64.zip in den Programmordner entpacken
#   3. .NET 10 prüfen – fehlt es, eine eigene Laufzeit nach <Programmordner>\dotnet laden (ohne Admin-Rechte)
#   4. die im Setup ausgewählten BullDeck-Plugins von GitHub nach %LocalAppData%\BullDeck\plugins laden
#   5. auf Wunsch ADB (Tablets am USB-Kabel) nach <Programmordner>\adb laden
#   6. die fifine-Software beenden, falls sie läuft
# Fortschritt steht zeilenweise in -Status (das Setup zeigt die letzte Zeile an), Fehler und Details in -Log.
# Am Ende schreibt es den Rückgabewert (0 = gut) in -Done.
#
# Zweiter Aufruf-Modus: -ListPlugins <datei> fragt nur ab, welche Plugins es auf GitHub gibt
# (alle öffentlichen Repositorys „BullDeck-…“ von bullworks-at mit einem Release, das ein Plugin-Paket enthält),
# und schreibt sie zeilenweise in die Datei: Repository <TAB> Anzeigename <TAB> Version <TAB> Download <TAB> Beschreibung.
# Bei einem Fehler steht in der ersten Zeile „FEHLER<TAB>Meldung“. Das Setup zeigt die Liste zur Auswahl an
# und übergibt die ausgewählten Zeilen beim Installieren als -PluginList <datei>.
param(
    [string] $Zip,
    [string] $AppDir,
    [string] $DataDir,
    [string] $Status,
    [string] $Log,
    [string] $Done,
    [string] $PluginList,
    [string] $ListPlugins,
    [switch] $Adb
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Fortschrittsbalken bremst Downloads in Windows PowerShell stark
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$Owner   = 'bullworks-at'
$Temp    = Join-Path ([IO.Path]::GetTempPath()) ('BullDeck-Setup-' + [Guid]::NewGuid().ToString('N'))
$Headers = @{ 'User-Agent' = 'BullDeck-Setup'; 'Accept' = 'application/vnd.github+json' }

function Say($t)  { Add-Content -LiteralPath $Status -Value $t -Encoding UTF8; Add-Content -LiteralPath $Log -Value $t -Encoding UTF8 }
function Note($t) { Add-Content -LiteralPath $Log -Value $t -Encoding UTF8 }

function GitHub($path) {
    try { return Invoke-RestMethod -Uri "https://api.github.com/$path" -Headers $Headers }
    catch {
        $code = 0
        if ($_.Exception.Response) { $code = [int]$_.Exception.Response.StatusCode }
        if ($code -eq 404) { return $null }
        if ($code -eq 403 -or $code -eq 429) {
            throw 'GitHub meldet zu viele Anfragen von diesem Anschluss (ohne Anmeldung sind 60 pro Stunde erlaubt). Bitte das Setup in einer Stunde nochmal starten.'
        }
        throw "GitHub nicht erreichbar: $($_.Exception.Message)"
    }
}

# Alle öffentlichen Plugin-Repositorys mit Release und Plugin-Paket
function FindPlugins {
    # Nur öffentliche Repositorys: Die Abfrage läuft ohne Anmeldung (liefert dann ohnehin nur öffentliche) und
    # zusätzlich wird jedes Repository auf „private = false“ und „visibility = public“ geprüft.
    # Archivierte Repositorys und Forks zählen nicht; „releases/latest“ liefert keine Entwürfe und Vorabversionen.
    $repos = GitHub "users/$Owner/repos?per_page=100&type=owner"
    $list = @()
    $public = @($repos | Where-Object {
        $_.name -like 'BullDeck-*' -and $_.private -eq $false -and $_.visibility -eq 'public' -and -not $_.archived -and -not $_.fork
    } | Sort-Object name)
    foreach ($r in $public) {
        $rel = GitHub "repos/$Owner/$($r.name)/releases/latest"
        if (-not $rel) { continue }
        $a = $rel.assets | Where-Object { $_.name -like '*.streamDeckPlugin' } | Select-Object -First 1
        if (-not $a) { $a = $rel.assets | Where-Object { $_.name -like '*.zip' } | Select-Object -First 1 }
        if (-not $a) { continue }   # kein Plugin (z. B. BullDeck-tablet, die Android-App)
        # „BullDeck-teams-control“ → „Teams Control“
        $words = $r.name.Substring('BullDeck-'.Length) -split '[-_]' | Where-Object { $_ } | ForEach-Object { $_.Substring(0, 1).ToUpper() + $_.Substring(1) }
        $desc = if ($r.description) { ($r.description -replace '[\t\r\n]+', ' ').Trim() } else { '' }
        $list += [pscustomobject]@{ Repo = $r.name; Name = ($words -join ' '); Tag = $rel.tag_name; Url = $a.browser_download_url; Desc = $desc }
    }
    return $list
}

function Download($url, $file) {
    if (-not $url.StartsWith("https://github.com/$Owner/", [StringComparison]::OrdinalIgnoreCase)) { throw "Unerwartete Download-Adresse: $url" }
    Invoke-WebRequest -Uri $url -OutFile $file -Headers @{ 'User-Agent' = 'BullDeck-Setup' } -UseBasicParsing
}

# Laufende BullDeck-Teile beenden (Oberfläche, Hintergrundprogramm, Plugins, unsichtbares Edge), sonst sind Dateien gesperrt.
function StopBullDeck {
    $gui = Join-Path $env:LOCALAPPDATA 'BullDeck\gui'
    $procs = Get-CimInstance Win32_Process | Where-Object {
        $_.ProcessId -ne $PID -and (
            ($_.ExecutablePath -and ($_.ExecutablePath.StartsWith($AppDir + '\', [StringComparison]::OrdinalIgnoreCase) -or
                                     $_.ExecutablePath.StartsWith($DataDir + '\', [StringComparison]::OrdinalIgnoreCase))) -or
            ($_.CommandLine -and ($_.CommandLine.IndexOf($DataDir + '\', [StringComparison]::OrdinalIgnoreCase) -ge 0 -or
                                  $_.CommandLine.IndexOf($gui, [StringComparison]::OrdinalIgnoreCase) -ge 0)))
    }
    if ($procs) {
        Say 'Beende laufendes BullDeck ...'
        foreach ($p in $procs) { Note "  beende $($p.Name) ($($p.ProcessId))"; Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }
        Start-Sleep -Seconds 2
    }
}

# Gibt es eine .NET-Laufzeit ab Version 10 (installiert oder schon im Programmordner)?
function HasDotnet10 {
    $roots = @("$env:ProgramFiles\dotnet", (Join-Path $AppDir 'dotnet'))
    foreach ($r in $roots) {
        $shared = Join-Path $r 'shared\Microsoft.NETCore.App'
        if (Test-Path $shared) {
            foreach ($d in Get-ChildItem -LiteralPath $shared -Directory) {
                if ($d.Name -match '^(\d+)\.' -and [int]$Matches[1] -ge 10) { return $r }
            }
        }
    }
    return $null
}

# ---------------------------------------------------------------- Modus: nur Plugins auflisten
if ($ListPlugins) {
    try {
        $lines = @(FindPlugins | ForEach-Object { "$($_.Repo)`t$($_.Name)`t$($_.Tag)`t$($_.Url)`t$($_.Desc)" })
        if ($lines.Count -eq 0) { $lines = @("FEHLER`tAuf GitHub wurden keine Plugins gefunden.") }
    }
    catch { $lines = @("FEHLER`t$($_.Exception.Message)") }
    Set-Content -LiteralPath $ListPlugins -Value $lines -Encoding UTF8
    exit 0
}

$AppDir  = $AppDir.TrimEnd('\')
$DataDir = $DataDir.TrimEnd('\')
$code = 0
try {
    New-Item -ItemType Directory -Force -Path $Temp, $AppDir, $DataDir | Out-Null
    Note "=== BullDeck-Setup $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') ==="
    Note "Programmordner: $AppDir"
    Note "Datenordner:    $DataDir"

    # ------------------------------------------------------------ 1./2. BullDeck
    StopBullDeck
    Say 'Entpacke BullDeck ...'
    $unpack = Join-Path $Temp 'app'
    Expand-Archive -LiteralPath $Zip -DestinationPath $unpack -Force
    if (-not (Test-Path (Join-Path $unpack 'BullDeckHost.exe')) -or -not (Test-Path (Join-Path $unpack 'gui\index.html'))) {
        throw 'Das heruntergeladene Paket ist unvollständig (BullDeckHost.exe oder gui\index.html fehlt).'
    }
    # Eigene Daten nie überschreiben (falls ein Paket so etwas doch enthält)
    $keep = @('config.json', 'plugins', 'icons', 'bulldeck-data', 'adb', 'dotnet', 'portable.txt')
    foreach ($item in Get-ChildItem -LiteralPath $unpack -Force) {
        if ($keep -contains $item.Name) { continue }
        Copy-Item -LiteralPath $item.FullName -Destination $AppDir -Recurse -Force
    }
    Say 'BullDeck ist entpackt.'

    # ------------------------------------------------------------ 3. .NET
    $private = Join-Path $AppDir 'dotnet'
    $found = HasDotnet10
    if (-not $found -or $found -eq $private) {
        # Kein installiertes .NET 10: eigene Laufzeit in den Programmordner (bzw. vorhandene auf den neuesten Stand bringen).
        # BullDeck.exe und BullDeckHost.exe suchen zuerst dort; Plugins bekommen sie von BullDeck über DOTNET_ROOT.
        Say 'Lade .NET 10 (einmalig, etwa 30 MB) ...'
        $script = Join-Path $Temp 'dotnet-install.ps1'
        Invoke-WebRequest -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script -UseBasicParsing
        & $script -Runtime dotnet -Channel 10.0 -Architecture x64 -InstallDir $private -NoPath *>&1 | ForEach-Object { Note "  $_" }
        if (-not (Test-Path (Join-Path $private 'dotnet.exe'))) { throw '.NET 10 konnte nicht geladen werden (Details im Protokoll).' }
        Say '.NET 10 ist eingerichtet.'
    }
    else { Note ".NET 10 gefunden: $found" }

    # ------------------------------------------------------------ 4. Plugins (im Setup ausgewählt)
    if ($PluginList -and (Test-Path -LiteralPath $PluginList)) {
        $pluginDir = Join-Path $DataDir 'plugins'
        New-Item -ItemType Directory -Force -Path $pluginDir | Out-Null
        foreach ($line in Get-Content -LiteralPath $PluginList -Encoding UTF8) {
            $p = $line -split "`t"
            if ($p.Count -lt 4 -or -not $p[0]) { continue }
            $repo = $p[0]; $name = $p[1]; $tag = $p[2]; $url = $p[3]
            try {
                Say "Lade Plugin $name $tag ..."
                $pfile = Join-Path $Temp ($repo + '.zip')
                Download $url $pfile
                $pdir = Join-Path $Temp ('p-' + $repo)
                Expand-Archive -LiteralPath $pfile -DestinationPath $pdir -Force
                # Ein Plugin ist ein Ordner „*.sdPlugin“ mit manifest.json (im Paket oben oder eine Ebene tiefer)
                $dirs = @(Get-ChildItem -LiteralPath $pdir -Directory -Recurse -Depth 1 | Where-Object { $_.Name -like '*.sdPlugin' -and (Test-Path (Join-Path $_.FullName 'manifest.json')) })
                if ($dirs.Count -eq 0) { Note "  ${repo}: im Paket ist kein .sdPlugin-Ordner – übersprungen"; continue }
                foreach ($f in $dirs) {
                    $target = Join-Path $pluginDir $f.Name
                    if (Test-Path $target) { Remove-Item -LiteralPath $target -Recurse -Force }
                    Move-Item -LiteralPath $f.FullName -Destination $target
                }
                Note "  $repo $tag installiert"
            }
            catch { Note "  ${repo}: $($_.Exception.Message)" }
        }
        Say 'Plugins sind geladen.'
    }

    # ------------------------------------------------------------ 5. ADB (Tablets am USB-Kabel)
    $adbDir = Join-Path $AppDir 'adb'
    if ($Adb -and -not (Test-Path (Join-Path $adbDir 'adb.exe'))) {
        try {
            Say 'Lade ADB von Google (für Tablets am USB-Kabel) ...'
            $pt = Join-Path $Temp 'platform-tools.zip'
            Invoke-WebRequest -Uri 'https://dl.google.com/android/repository/platform-tools-latest-windows.zip' -OutFile $pt -UseBasicParsing
            $ptDir = Join-Path $Temp 'pt'
            Expand-Archive -LiteralPath $pt -DestinationPath $ptDir -Force
            New-Item -ItemType Directory -Force -Path $adbDir | Out-Null
            foreach ($f in 'adb.exe', 'AdbWinApi.dll', 'AdbWinUsbApi.dll', 'NOTICE.txt') {
                Copy-Item (Join-Path $ptDir ('platform-tools\' + $f)) $adbDir -Force
            }
            Say 'ADB ist geladen.'
        }
        catch { Note "ADB konnte nicht geladen werden: $($_.Exception.Message). Tablets gehen dann nur über Bluetooth." }
    }

    # ------------------------------------------------------------ 6. fifine-Software beenden
    # Die Original-Software „fifine Control Deck“ darf nicht gleichzeitig laufen (sie überschreibt die Tastenbilder)
    $fifine = Get-Process | Where-Object { $_.ProcessName -like 'fifine*' }
    if ($fifine) { Say 'Beende „fifine Control Deck“ ...'; $fifine | Stop-Process -Force -ErrorAction SilentlyContinue }

    Say 'Fertig.'
}
catch {
    $code = 1
    Say "Fehler: $($_.Exception.Message)"
}
finally {
    if (Test-Path $Temp) { Remove-Item -LiteralPath $Temp -Recurse -Force -ErrorAction SilentlyContinue }
    Set-Content -LiteralPath $Done -Value $code -Encoding ASCII
}
exit $code
