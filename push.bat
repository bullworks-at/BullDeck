@echo off
chcp 65001 >nul
setlocal EnableExtensions
rem ---------------------------------------------------------------
rem  push.bat - lokale Änderungen dieses Repositorys auf GitHub hochladen
rem  (nur hochladen, holt nichts von GitHub)
rem
rem  Ablauf:
rem   1. Frage, ob die Versionsnummer erhöht werden soll
rem   2. Liste der Änderungen, Bestätigung, kurze Beschreibung
rem   3. Speichern (commit) und Hochladen (push)
rem   4. Auf Wunsch Release vX.Y.Z auf GitHub veröffentlichen
rem      (nur wenn es für die Version noch keines gibt; braucht die GitHub CLI "gh")
rem
rem  Dieselbe Datei liegt in allen Repositorys (BullDeck, Plugins, Android-Apps).
rem  Wo die Versionsnummer steht, erkennt sie selbst:
rem   BullDeck       Directory.Build.props
rem   Plugins        <Name>.csproj und sdPlugin\manifest.json
rem   Android-Apps   app\build.gradle.kts (versionName, versionCode +1)
rem ---------------------------------------------------------------
cd /d "%~dp0"
title Hochladen nach GitHub - %CD%

rem --- Git suchen: zuerst im PATH, sonst das von GitHub Desktop mitgelieferte
set "GIT="
where git >nul 2>&1 && set "GIT=git"
if not defined GIT (
  for /d %%D in ("%LOCALAPPDATA%\GitHubDesktop\app-*") do (
    if exist "%%~D\resources\app\git\cmd\git.exe" set "GIT=%%~D\resources\app\git\cmd\git.exe"
  )
)
if not defined GIT (
  echo Git wurde nicht gefunden.
  echo Bitte "Git for Windows" installieren: https://git-scm.com/download/win
  goto :ende
)
if not exist ".git" (
  echo Dieser Ordner ist kein Git-Repository: %CD%
  goto :ende
)

for /f "delims=" %%B in ('call "%GIT%" rev-parse --abbrev-ref HEAD') do set "BRANCH=%%B"
echo Repository: %CD%
echo Branch:     %BRANCH%
echo.

rem --- 1. Versionsnummer (der PowerShell-Teil steht am Ende dieser Datei)
set "NEWVER="
set "CURVER="
set "PUSH_SELF=%~f0"
set "PUSH_VERFILE=%TEMP%\push-version-%RANDOM%.txt"
set "PUSH_CURFILE=%TEMP%\push-current-%RANDOM%.txt"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$s = [IO.File]::ReadAllText($env:PUSH_SELF); Invoke-Expression $s.Substring($s.IndexOf('#' + 'PS-VERSION'))"
if errorlevel 2 (
  echo.
  echo Die Versionsnummer konnte nicht geändert werden, es wurde nichts hochgeladen.
  goto :ende
)
if exist "%PUSH_VERFILE%" (
  set /p NEWVER=<"%PUSH_VERFILE%"
  del "%PUSH_VERFILE%" 2>nul
)
if exist "%PUSH_CURFILE%" (
  set /p CURVER=<"%PUSH_CURFILE%"
  del "%PUSH_CURFILE%" 2>nul
)
echo.

rem --- 2. Gibt es etwas hochzuladen?
set "CHANGES="
for /f "delims=" %%L in ('call "%GIT%" status --porcelain') do set "CHANGES=1"
set "AHEAD=0"
for /f %%N in ('call "%GIT%" rev-list --count "@{u}..HEAD" 2^>nul') do set "AHEAD=%%N"

if not defined CHANGES if "%AHEAD%"=="0" (
  echo Keine Änderungen - alles ist schon auf GitHub.
  call :release
  goto :ende
)

if defined CHANGES (
  echo Geänderte Dateien:
  echo   M = geändert   A/?? = neu   D = gelöscht   R = umbenannt
  echo.
  "%GIT%" status --short
  echo.
)
if not "%AHEAD%"=="0" echo Dazu %AHEAD% bereits gespeicherte, noch nicht hochgeladene Änderung^(en^).
echo.
choice /c JN /m "Diese Änderungen auf GitHub hochladen"
if errorlevel 2 (
  echo Abgebrochen, es wurde nichts hochgeladen.
  if defined NEWVER echo Die neue Versionsnummer %NEWVER% ist lokal eingetragen und wird beim nächsten Mal mit hochgeladen.
  goto :ende
)

if defined CHANGES (
  set "MSG="
  set /p "MSG=Kurze Beschreibung der Änderung (Enter = automatisch): "
  call :commit || goto :fehler
)

rem --- 3. Hochladen
echo.
echo Lade hoch ...
"%GIT%" push origin "%BRANCH%"
if errorlevel 1 (
  echo.
  echo Hochladen fehlgeschlagen.
  echo Wenn GitHub neuere Änderungen hat: in GitHub Desktop "Pull origin" und danach push.bat erneut starten.
  echo Wenn die Anmeldung fehlschlägt: "Git for Windows" installieren, dann fragt Git einmal nach dem GitHub-Login.
  goto :ende
)
echo.
echo Fertig - alles ist auf GitHub.
if defined NEWVER echo Neue Version: %NEWVER%
call :release
goto :ende

:release
rem --- 4. Release veröffentlichen (GitHub baut danach die Dateien und hängt sie an)
set "RELVER=%NEWVER%"
if not defined RELVER set "RELVER=%CURVER%"
if not defined RELVER exit /b 0
set "GH="
where gh >nul 2>&1 && set "GH=gh"
if not defined GH if exist "%ProgramFiles%\GitHub CLI\gh.exe" set "GH=%ProgramFiles%\GitHub CLI\gh.exe"
if not defined GH (
  echo.
  echo Hinweis: Ein Release kann diese Datei nur mit der GitHub CLI veröffentlichen.
  echo   Einmalig installieren: winget install GitHub.cli   danach: gh auth login
  echo   Oder von Hand auf der Release-Seite des Repositorys: "Draft a new release", Version %RELVER%
  exit /b 0
)
"%GH%" auth status >nul 2>&1
if errorlevel 1 (
  echo.
  echo Hinweis: Die GitHub CLI ist nicht angemeldet - einmalig "gh auth login" ausführen, dann klappt auch das Release.
  exit /b 0
)
rem Schreibweise des Tags wie beim letzten Release (BullDeck: v0.2.0, Plugins und Apps: 1.0.2);
rem gibt es noch keines: BullDeck mit "v", sonst ohne
set "LASTTAG="
for /f "delims=" %%T in ('call "%GH%" release view --json tagName -q .tagName 2^>nul') do set "LASTTAG=%%T"
set "TAG=%RELVER%"
if defined LASTTAG (
  if /i "%LASTTAG:~0,1%"=="v" set "TAG=v%RELVER%"
) else (
  if exist "Directory.Build.props" set "TAG=v%RELVER%"
)
"%GH%" release view "%TAG%" >nul 2>&1
if not errorlevel 1 (
  echo Release %TAG% gibt es auf GitHub schon.
  exit /b 0
)
echo.
choice /c JN /m "Release %TAG% auf GitHub veröffentlichen"
if errorlevel 2 exit /b 0
rem Versionen mit Zusatz wie 1.2.3-beta werden als Vorabversion veröffentlicht
set "PRE="
echo %RELVER%| findstr /c:"-" >nul && set "PRE=--prerelease"
"%GH%" release create "%TAG%" --target "%BRANCH%" --title "%TAG%" --generate-notes %PRE%
if errorlevel 1 (
  echo.
  echo Das Release konnte nicht veröffentlicht werden - siehe Meldung oben.
  exit /b 0
)
echo.
echo Release %TAG% ist veröffentlicht. GitHub baut jetzt die Dateien und hängt sie an ^(dauert einige Minuten^).
exit /b 0

:commit
rem Beschreibung über eine Datei übergeben, damit Sonderzeichen wie " & ! nicht stören
setlocal EnableDelayedExpansion
if not defined MSG (
  if defined NEWVER (set "MSG=Version !NEWVER!") else set "MSG=Änderungen vom %DATE% %TIME:~0,5%"
) else (
  if defined NEWVER set "MSG=!MSG! (Version !NEWVER!)"
)
set "MSGFILE=%TEMP%\push-commit-%RANDOM%.txt"
> "!MSGFILE!" echo(!MSG!
"%GIT%" add -A || (del "!MSGFILE!" & exit /b 1)
"%GIT%" commit -q -F "!MSGFILE!"
set "RC=!errorlevel!"
del "!MSGFILE!" 2>nul
exit /b !RC!

:fehler
echo.
echo Speichern der Änderungen ist fehlgeschlagen, es wurde nichts hochgeladen.

:ende
echo.
pause
endlocal
goto :eof

rem ===============================================================
rem  Ab hier PowerShell: Versionsnummer anzeigen und auf Wunsch erhöhen.
rem  Rückgabe: 0 = erhöht (neue Nummer in $env:PUSH_VERFILE), 1 = unverändert, 2 = Fehler
rem ===============================================================
#PS-VERSION
$ErrorActionPreference = 'Stop'

# Datei lesen/schreiben, ohne Zeilenenden oder BOM zu verändern
function Read-Text($path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    $text = [Text.Encoding]::UTF8.GetString($bytes)
    if ($bom) { $text = $text.Substring(1) }
    return @{ Text = $text; Bom = $bom }
}
function Write-Text($path, $file) {
    [IO.File]::WriteAllText($path, $file.Text, (New-Object Text.UTF8Encoding($file.Bom)))
}
# Ersetzt genau eine Fundstelle (Gruppe 1 des Musters) durch den neuen Wert
function Set-Value($path, $pattern, $value) {
    $file = Read-Text $path
    $m = [regex]::Match($file.Text, $pattern)
    if (-not $m.Success) { throw "Versionsnummer nicht gefunden in $path" }
    $g = $m.Groups[1]
    $file.Text = $file.Text.Substring(0, $g.Index) + $value + $file.Text.Substring($g.Index + $g.Length)
    Write-Text $path $file
}
function Get-Value($path, $pattern) {
    $m = [regex]::Match((Read-Text $path).Text, $pattern)
    if (-not $m.Success) { throw "Versionsnummer nicht gefunden in $path" }
    return $m.Groups[1].Value
}

# Version zerlegen: "0.9.6-beta" -> Zahlen 0,9,6 und Zusatz "-beta"
function Split-Version($v) {
    $m = [regex]::Match($v, '^(\d+)(?:\.(\d+))?(?:\.(\d+))?(.*)$')
    if (-not $m.Success) { return $null }
    $n = @(1..3 | ForEach-Object { if ($m.Groups[$_].Success) { [int]$m.Groups[$_].Value } else { 0 } })
    return @{ Numbers = $n; Suffix = $m.Groups[4].Value }
}
function Compare-Version($a, $b) {
    $x = Split-Version $a; $y = Split-Version $b
    for ($i = 0; $i -lt 3; $i++) {
        if ($x.Numbers[$i] -ne $y.Numbers[$i]) { return [Math]::Sign($x.Numbers[$i] - $y.Numbers[$i]) }
    }
    return 0
}

try {
    # Welches Projekt ist das?
    $props   = 'Directory.Build.props'
    $csproj  = (Get-ChildItem -Filter *.csproj -File | Select-Object -First 1).Name
    if (-not $csproj) { $csproj = 'kein-projekt.csproj' }
    $manifest = 'sdPlugin\manifest.json'
    $gradle  = 'app\build.gradle.kts'
    $xmlVersion = '<Version>([^<]+)</Version>'

    if (Test-Path $props) {
        $kind = 'BullDeck'; $current = Get-Value $props $xmlVersion
    } elseif (Test-Path $csproj) {
        $kind = 'Plugin'; $current = Get-Value $csproj $xmlVersion
    } elseif (Test-Path $gradle) {
        $kind = 'Android-App'; $current = Get-Value $gradle 'versionName\s*=\s*"([^"]+)"'
        $code = [int](Get-Value $gradle 'versionCode\s*=\s*(\d+)')
    } else {
        Write-Host 'Keine Versionsnummer in diesem Repository gefunden - Versionsabfrage wird übersprungen.'
        exit 1
    }

    # Aktuelle Version an die BAT zurückgeben (für das Release, wenn nicht erhöht wird)
    if ($env:PUSH_CURFILE) { [IO.File]::WriteAllText($env:PUSH_CURFILE, $current) }

    if ($kind -eq 'Android-App') { Write-Host "Aktuelle Version von ${kind}: $current (versionCode $code)" }
    else { Write-Host "Aktuelle Version von ${kind}: $current" }

    do { $a = (Read-Host 'Version erhöhen? [J/N]').Trim().ToUpper() } while ($a -ne 'J' -and $a -ne 'N')
    if ($a -eq 'N') { exit 1 }

    $p = Split-Version $current
    if (-not $p) { throw "Versionsnummer '$current' hat ein unbekanntes Format" }
    $ma, $mi, $pa = $p.Numbers
    $sfx = $p.Suffix
    $patch = "$ma.$mi.$($pa + 1)$sfx"
    $minor = "$ma.$($mi + 1).0$sfx"
    $major = "$($ma + 1).0.0$sfx"

    Write-Host ''
    Write-Host "  1 = Fehlerbehebung  -> $patch   (Enter)"
    Write-Host "  2 = Neue Funktion   -> $minor"
    Write-Host "  3 = Große Änderung  -> $major"
    Write-Host '  4 = Selbst eingeben'
    while ($true) {
        $c = (Read-Host 'Auswahl').Trim()
        if ($c -eq '' -or $c -eq '1') { $new = $patch; break }
        if ($c -eq '2') { $new = $minor; break }
        if ($c -eq '3') { $new = $major; break }
        if ($c -eq '4') {
            $new = (Read-Host 'Neue Versionsnummer (z. B. 1.2.3)').Trim()
            if ($new -notmatch '^\d+(\.\d+){0,2}(-[0-9A-Za-z.]+)?$') { Write-Host 'Ungültiges Format, bitte z. B. 1.2.3 oder 1.2.3-beta eingeben.'; continue }
            if ($kind -ne 'Android-App' -and $new -match '-') { Write-Host 'Bitte nur Zahlen eingeben, z. B. 1.2.3.'; continue }
            $cmp = Compare-Version $new $current
            if ($cmp -lt 0 -or ($cmp -eq 0 -and $new -eq $current)) { Write-Host "Die neue Nummer muss höher sein als $current."; continue }
            break
        }
        Write-Host 'Bitte 1, 2, 3, 4 oder Enter.'
    }

    switch ($kind) {
        'BullDeck' {
            Set-Value $props $xmlVersion $new
        }
        'Plugin' {
            Set-Value $csproj $xmlVersion $new
            # Stream-Deck-Manifest erwartet vier Stellen: 1.2.3 -> 1.2.3.0
            $n = (Split-Version $new).Numbers
            Set-Value $manifest '"Version"\s*:\s*"([^"]+)"' ("{0}.{1}.{2}.0" -f $n[0], $n[1], $n[2])
        }
        'Android-App' {
            Set-Value $gradle 'versionName\s*=\s*"([^"]+)"' $new
            Set-Value $gradle 'versionCode\s*=\s*(\d+)' ([string]($code + 1))
        }
    }

    if ($kind -eq 'Android-App') { Write-Host "Neue Version: $new (versionCode $($code + 1))" }
    else { Write-Host "Neue Version: $new" }
    [IO.File]::WriteAllText($env:PUSH_VERFILE, $new)
    exit 0
}
catch {
    Write-Host "Fehler: $($_.Exception.Message)"
    exit 2
}
