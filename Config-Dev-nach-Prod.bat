@echo off
rem Konfiguration der Entwicklungs-Version (bin\config.json, wahlweise icons und plugins)
rem in die installierte Version kopieren. Vorher wird dort eine Sicherung angelegt.
rem Laeuft die installierte Version, wird gefragt und sie wird beendet.
setlocal
set "BD_REPO=%~dp0"
set "BD_SELF=%~f0"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s = [IO.File]::ReadAllText($env:BD_SELF, [Text.Encoding]::UTF8); $i = $s.IndexOf('#' + 'POWERSHELL'); Invoke-Expression $s.Substring($i)"
echo.
pause
exit /b

#POWERSHELL
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [Text.Encoding]::UTF8 } catch { }
function Titel($t)  { Write-Host ""; Write-Host "=== $t" -ForegroundColor Cyan }
function Ok($t)     { Write-Host "  [OK]      $t" -ForegroundColor Green }
function Warnung($t){ Write-Host "  [ACHTUNG] $t" -ForegroundColor Yellow }
function Fehler($t) { Write-Host "  [FEHLER]  $t" -ForegroundColor Red }
function Info($t)   { Write-Host "            $t" }
function Frage($t, $def = 'J') { $a = Read-Host "  $t ($(if ($def -eq 'J') {'J/n'} else {'j/N'}))"; if ($a -eq '') { $a = $def }; return $a -match '^[jJyY]' }

$Repo   = $env:BD_REPO.TrimEnd('\')
$DevDir = Join-Path $Repo 'bin'
$Merk   = Join-Path $Repo 'bin\bulldeck-data\prod-pfad.txt'

# ---------------------------------------------------------------- 1. Dev
Titel "1/5  Entwicklungs-Version (Quelle)"
$devCfg = Join-Path $DevDir 'config.json'
if (-not (Test-Path $devCfg)) { Fehler "Keine config.json in $DevDir"; exit 1 }
try { Get-Content $devCfg -Raw | ConvertFrom-Json | Out-Null } catch { Fehler "config.json der Dev-Version ist kein gültiges JSON – nichts kopiert"; exit 1 }
Ok "Quelle: $DevDir"
Info ("config.json vom " + (Get-Item $devCfg).LastWriteTime.ToString('dd.MM.yyyy HH:mm'))

# ---------------------------------------------------------------- 2. Prod finden
Titel "2/5  Installierte Version (Ziel)"
function DataDirOf([string]$appDir) {
    # Datenordner wie in BullDeck (AppPaths): portabel neben der EXE, sonst %LocalAppData%\BullDeck
    if ((Test-Path (Join-Path $appDir 'config.json')) -or (Test-Path (Join-Path $appDir 'portable.txt'))) { return $appDir }
    return (Join-Path $env:LOCALAPPDATA 'BullDeck')
}
$kand = New-Object System.Collections.Generic.List[string]
if (Test-Path $Merk) { $m = (Get-Content $Merk -Raw).Trim(); if ($m -and (Test-Path (Join-Path $m 'BullDeck.exe'))) { $kand.Add($m) } }
foreach ($p in Get-Process -Name 'BullDeck','BullDeckHost' -ErrorAction SilentlyContinue) {
    try { $d = Split-Path $p.Path -Parent } catch { continue }
    if ($d -and -not $d.StartsWith($Repo, [StringComparison]::OrdinalIgnoreCase) -and -not $kand.Contains($d)) { $kand.Add($d) }
}
foreach ($d in @((Join-Path $env:LOCALAPPDATA 'Programs\BullDeck'), (Join-Path $env:LOCALAPPDATA 'BullDeck'))) {
    if ((Test-Path (Join-Path $d 'BullDeck.exe')) -and -not $kand.Contains($d)) { $kand.Add($d) }
}
for ($i = 0; $i -lt $kand.Count; $i++) { Info ("{0} = {1}" -f ($i + 1), $kand[$i]) }
Info "oder den Programmordner der installierten Version eingeben (dort liegt BullDeck.exe)"
$w = Read-Host "  Auswahl$(if ($kand.Count) { ' [1]' })"
if ($w -eq '' -and $kand.Count) { $w = '1' }
$prodApp = if ($w -match '^\d+$' -and [int]$w -ge 1 -and [int]$w -le $kand.Count) { $kand[[int]$w - 1] } else { $w.Trim('"', ' ') }
if (-not $prodApp -or -not (Test-Path (Join-Path $prodApp 'BullDeck.exe'))) { Fehler "In '$prodApp' liegt keine BullDeck.exe"; exit 1 }
if ($prodApp.TrimEnd('\').StartsWith($Repo, [StringComparison]::OrdinalIgnoreCase)) { Fehler "Das ist die Entwicklungs-Version selbst"; exit 1 }
$prodData = DataDirOf $prodApp
Ok "Programmordner: $prodApp"
Ok "Datenordner:    $prodData"
New-Item -ItemType Directory -Force -Path (Split-Path $Merk) | Out-Null
Set-Content -LiteralPath $Merk -Value $prodApp -Encoding UTF8

# ---------------------------------------------------------------- 3. Was kopieren
Titel "3/5  Was soll kopiert werden?"
Info "config.json (Decks, Menüs, Tasten, Tablets) und alle Icons, die darin verwendet werden, werden immer kopiert."
$mitIcons   = Frage "Zusätzlich den ganzen Ordner icons ergänzen (auch nicht verwendete Icons)?" 'N'
$mitPlugins = Frage "Auch importierte Plugins (plugins) ergänzen?" 'N'
Info "Protokolle, Zwischenspeicher und Plugin-Einstellungen (bulldeck-data) werden nicht kopiert."

# ---------------------------------------------------------------- 4. Prod beenden, sichern
Titel "4/5  Installierte Version beenden und sichern"
$procs = Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($prodApp.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) }
if ($procs) {
    Warnung "Die installierte Version läuft gerade ($($procs.Count) Prozess(e))."
    if (-not (Frage "Beenden? Sonst kann sie die kopierte Konfiguration wieder überschreiben" 'J')) { Info "Abgebrochen – nichts kopiert."; exit 1 }
    $procs | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Seconds 2
    Ok "Beendet"
} else { Ok "Läuft nicht" }
$prodCfg = Join-Path $prodData 'config.json'
if (Test-Path $prodCfg) {
    $bak = Join-Path $prodData ('config-sicherung-vor-dev-kopie-' + (Get-Date -Format 'yyyy-MM-dd-HHmmss') + '.json')
    Copy-Item -LiteralPath $prodCfg -Destination $bak
    Ok "Sicherung: $bak"
} else { Info "Bisher keine config.json im Ziel" }

# ---------------------------------------------------------------- 5. Kopieren
Titel "5/5  Kopieren"
New-Item -ItemType Directory -Force -Path $prodData | Out-Null
Copy-Item -LiteralPath $devCfg -Destination $prodCfg -Force
Ok "config.json kopiert"
function Ergaenze($name) {
    $src = Join-Path $DevDir $name; $dst = Join-Path $prodData $name
    if (-not (Test-Path $src)) { Info "${name} gibt es in der Dev-Version nicht"; return }
    # nur ergänzen und neuere Dateien ersetzen, im Ziel nichts löschen
    & robocopy $src $dst /E /XO /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { Fehler "${name}: robocopy meldet Fehler $LASTEXITCODE" } else { Ok "${name} ergänzt" }
}
# Alle in config.json verwendeten Icons (Feld „icon“ überall in Decks, Menüs und Tasten) mitkopieren
$used = New-Object System.Collections.Generic.HashSet[string]([StringComparer]::OrdinalIgnoreCase)
function Sammle($n) {
    if ($n -is [System.Management.Automation.PSCustomObject]) {
        foreach ($pr in $n.PSObject.Properties) {
            if ($pr.Name -eq 'icon' -and $pr.Value -is [string] -and $pr.Value -ne '' -and $pr.Value -ne 'none') { [void]$used.Add($pr.Value) }
            else { Sammle $pr.Value }
        }
    } elseif ($n -is [System.Collections.IEnumerable] -and $n -isnot [string]) { foreach ($x in $n) { Sammle $x } }
}
Sammle (Get-Content $devCfg -Raw -Encoding UTF8 | ConvertFrom-Json)
$kopiert = 0; $fehlt = 0; $absolut = 0; $gleich = 0
foreach ($ic in $used) {
    if ([IO.Path]::IsPathRooted($ic)) {
        # Absoluter Pfad (z. B. Programm-Icon): gilt für beide Versionen, nur prüfen
        if (-not (Test-Path -LiteralPath $ic)) { Warnung "Icon fehlt: $ic"; $fehlt++ } else { $absolut++ }
        continue
    }
    $rel = $ic -replace '/', '\'
    if ($rel -match '(^|\\)\.\.(\\|$)') { Warnung "Icon-Pfad außerhalb des Datenordners übersprungen: $ic"; continue }
    $src = Join-Path $DevDir $rel; $dst = Join-Path $prodData $rel
    if (-not (Test-Path -LiteralPath $src)) { Warnung "Icon fehlt in der Dev-Version: $ic"; $fehlt++; continue }
    if ((Test-Path -LiteralPath $dst) -and (Get-Item -LiteralPath $dst).LastWriteTime -ge (Get-Item -LiteralPath $src).LastWriteTime) { $gleich++; continue }
    New-Item -ItemType Directory -Force -Path (Split-Path $dst) | Out-Null
    Copy-Item -LiteralPath $src -Destination $dst -Force
    $kopiert++
}
Ok "Verwendete Icons: $($used.Count) – kopiert $kopiert, schon aktuell $gleich, mit festem Pfad $absolut"
if ($fehlt) { Warnung "$fehlt Icon(s) nicht gefunden (siehe oben)" }
if ($mitIcons)   { Ergaenze 'icons' }
if ($mitPlugins) { Ergaenze 'plugins' }
Info "Hinweis: Tablets müssen ggf. in der installierten Version neu zugelassen werden, falls dort andere Bluetooth-Daten gespeichert waren."

if (Frage "Installierte Version jetzt starten?" 'J') {
    Start-Process -FilePath (Join-Path $prodApp 'BullDeck.exe') -WorkingDirectory $prodApp
    Ok "Gestartet"
}
Write-Host ""
Ok "Fertig."
exit 0
