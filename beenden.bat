@echo off
rem BullDeck komplett beenden: Oberflaeche, Hintergrunddienst, alle Plugins,
rem unsichtbares Edge der HTML-Plugins und ADB fuer Tablets.
rem Funktioniert im Entwicklungsordner (Programm in bin\) und in einer Installation (Programm im selben Ordner).
cd /d "%~dp0"
set "BDDIR=%~dp0"
if exist "%~dp0bin\BullDeckHost.exe" set "BDDIR=%~dp0bin\"
echo Beende BullDeck ...

rem 1. Erst freundlich beenden (gibt z. B. den reservierten Platz der Deck-Fenster frei), dann erzwingen
taskkill /im BullDeck.exe >nul 2>&1
taskkill /im BullDeckHost.exe >nul 2>&1
timeout /t 2 /nobreak >nul
taskkill /im BullDeck.exe /t /f >nul 2>&1
taskkill /im BullDeckHost.exe /t /f >nul 2>&1

rem 2. Alles, was noch aus dem BullDeck-Ordner laeuft (Plugins, adb) oder ihn bzw. das Profil der Oberflaeche
rem    in der Befehlszeile hat (Node-Plugins, unsichtbares Edge). Andere Programme bleiben unberuehrt.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$dir = $env:BDDIR.TrimEnd('\'); $gui = Join-Path $env:LOCALAPPDATA 'BullDeck\gui'; $n = 0;" ^
  "Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -ne $PID -and (" ^
  "  ($_.ExecutablePath -and $_.ExecutablePath.StartsWith($dir + '\', 'OrdinalIgnoreCase')) -or" ^
  "  ($_.CommandLine -and ($_.CommandLine.IndexOf($dir + '\', [StringComparison]::OrdinalIgnoreCase) -ge 0 -or" ^
  "                        $_.CommandLine.IndexOf($gui, [StringComparison]::OrdinalIgnoreCase) -ge 0))) } |" ^
  "ForEach-Object { Write-Host ('  beende ' + $_.Name + ' (' + $_.ProcessId + ')'); $n++; Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue };" ^
  "if ($n -eq 0) { Write-Host '  keine weiteren Teile gefunden' }"

echo Fertig.
timeout /t 3 >nul
