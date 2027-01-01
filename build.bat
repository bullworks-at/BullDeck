@echo off
cd /d "%~dp0"
echo Beende alle Teile von BullDeck (sonst sind die Dateien gesperrt) ...
rem 1. Oberflaeche und Hintergrunddienst samt allen gestarteten Programmen (Prozessbaum)
taskkill /im BullDeck.exe /t /f >nul 2>&1
taskkill /im BullDeckHost.exe /t /f >nul 2>&1
rem 2. Was sonst noch zu BullDeck gehoert: Programme aus bin\ (Plugins), Node-Plugins und
rem    unsichtbares Edge mit Profil in bin\bulldeck-data sowie das App-Fenster (Profil %LOCALAPPDATA%\BullDeck\gui).
rem    Andere Programme (z. B. dein normales Edge oder andere Node-Programme) bleiben unberuehrt.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$bin = Join-Path (Get-Location) 'bin'; $gui = Join-Path $env:LOCALAPPDATA 'BullDeck\gui';" ^
  "Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -ne $PID -and (" ^
  "  ($_.ExecutablePath -and $_.ExecutablePath.StartsWith($bin + '\', 'OrdinalIgnoreCase')) -or" ^
  "  ($_.CommandLine -and ($_.CommandLine.IndexOf($bin + '\', [StringComparison]::OrdinalIgnoreCase) -ge 0 -or" ^
  "                        $_.CommandLine.IndexOf($gui, [StringComparison]::OrdinalIgnoreCase) -ge 0))) } |" ^
  "ForEach-Object { Write-Host ('  beende ' + $_.Name + ' (' + $_.ProcessId + ')'); Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }"
timeout /t 1 /nobreak >nul

rem Designvorlage bullworks-design: neueste Fassung von GitHub nach gui\bullworks-design.css holen
if exist "%~dp0bullworks-design.json" (
  powershell -NoProfile -ExecutionPolicy Bypass -Command "$p='%~dp0'.TrimEnd('\'); $d=$p; while ($d -and -not (Test-Path (Join-Path $d 'bullworks-design\design-update.ps1'))) { $d = Split-Path $d -Parent }; if ($d) { & (Join-Path $d 'bullworks-design\design-update.ps1') -Project $p; exit $LASTEXITCODE } else { Write-Host 'Designvorlage: Ordner bullworks-design nicht gefunden - bitte das Repo bullworks-design neben deine Projekte klonen.'; exit 1 }"
)

echo Baue BullDeckHost.exe (Deck, Plugins, Schnittstelle) ...
dotnet publish src\BullDeckHost.csproj -c Release -o bin
if errorlevel 1 goto fehler
echo Baue BullDeck.exe (Oberflaeche) ...
dotnet publish gui-app\BullDeck.csproj -c Release -o bin
if errorlevel 1 goto fehler

rem Teams Control ist ein eigenes Repository (github.com/bullworks-at/BullDeck-teams-control).
rem Liegt es neben diesem Ordner (..\BullDeck-teams-control, frueher ..\teams-control) oder in plugins\teams, wird es gleich mitgebaut.
set TEAMS=
if exist ..\teams-control\TeamsControl.csproj set TEAMS=..\teams-control\TeamsControl.csproj
if exist ..\BullDeck-teams-control\TeamsControl.csproj set TEAMS=..\BullDeck-teams-control\TeamsControl.csproj
if exist plugins\teams\TeamsControl.csproj set TEAMS=plugins\teams\TeamsControl.csproj
if defined TEAMS (
  echo Baue Plugin Teams Control ...
  dotnet publish %TEAMS% -c Release -o bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin
  if errorlevel 1 goto fehler
  if not exist bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin\manifest.json (
    echo FEHLER: bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin\manifest.json fehlt nach dem Bauen.
    goto fehler
  )
)

rem Fusion Control ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-fusion-control).
if exist ..\BullDeck-fusion-control\FusionControl.csproj (
  echo Baue Plugin Fusion Control ...
  dotnet publish ..\BullDeck-fusion-control\FusionControl.csproj -c Release -o bin\plugins\com.github.bullworks-at.fusioncontrol.sdPlugin
  if errorlevel 1 goto fehler
)

rem Sound Control ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-sound-control).
if exist ..\BullDeck-sound-control\SoundControl.csproj (
  echo Baue Plugin Sound Control ...
  dotnet publish ..\BullDeck-sound-control\SoundControl.csproj -c Release -o bin\plugins\com.github.bullworks-at.soundcontrol.sdPlugin
  if errorlevel 1 goto fehler
)

rem Claude Desktop Usage ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-claude-desktop-usage).
if exist ..\BullDeck-claude-desktop-usage\ClaudeDesktopUsage.csproj (
  echo Baue Plugin Claude Desktop Usage ...
  dotnet publish ..\BullDeck-claude-desktop-usage\ClaudeDesktopUsage.csproj -c Release -o bin\plugins\com.github.bullworks-at.claudedesktopusage.sdPlugin
  if errorlevel 1 goto fehler
)

rem Dictation ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-dictation).
if exist ..\BullDeck-dictation\Dictation.csproj (
  echo Baue Plugin Dictation ...
  dotnet publish ..\BullDeck-dictation\Dictation.csproj -c Release -o bin\plugins\com.github.bullworks-at.dictation.sdPlugin
  if errorlevel 1 goto fehler
)

rem Copilot Control ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-copilot-control).
if exist ..\BullDeck-copilot-control\CopilotControl.csproj (
  echo Baue Plugin Copilot Control ...
  dotnet publish ..\BullDeck-copilot-control\CopilotControl.csproj -c Release -o bin\plugins\com.github.bullworks-at.copilotcontrol.sdPlugin
  if errorlevel 1 goto fehler
)

rem Browser-Favoriten ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-browser-favoriten).
if exist ..\BullDeck-browser-favoriten\BrowserFavoriten.csproj (
  echo Baue Plugin Browser-Favoriten ...
  dotnet publish ..\BullDeck-browser-favoriten\BrowserFavoriten.csproj -c Release -o bin\plugins\com.github.bullworks-at.browserfavoriten.sdPlugin
  if errorlevel 1 goto fehler
)

rem Snowman Shooter ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-snowman-shooter).
if exist ..\BullDeck-snowman-shooter\SnowmanShooter.csproj (
  echo Baue Plugin Snowman Shooter ...
  dotnet publish ..\BullDeck-snowman-shooter\SnowmanShooter.csproj -c Release -o bin\plugins\com.github.bullworks-at.snowmanshooter.sdPlugin
  if errorlevel 1 goto fehler
)

rem Zwischenablage ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-Zwischenablage).
if exist ..\BullDeck-Zwischenablage\Zwischenablage.csproj (
  echo Baue Plugin Zwischenablage ...
  dotnet publish ..\BullDeck-Zwischenablage\Zwischenablage.csproj -c Release -o bin\plugins\com.github.bullworks-at.zwischenablage.sdPlugin
  if errorlevel 1 goto fehler
)

rem Home Assistant Control ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-home-assistant).
if exist ..\BullDeck-home-assistant\HomeAssistantControl.csproj (
  echo Baue Plugin Home Assistant Control ...
  dotnet publish ..\BullDeck-home-assistant\HomeAssistantControl.csproj -c Release -o bin\plugins\com.github.bullworks-at.homeassistantcontrol.sdPlugin
  if errorlevel 1 goto fehler
)

rem Bambu Status ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-bambu-status).
if exist ..\BullDeck-bambu-status\BambuStatus.csproj (
  echo Baue Plugin Bambu Status ...
  dotnet publish ..\BullDeck-bambu-status\BambuStatus.csproj -c Release -o bin\plugins\com.github.bullworks-at.bambustatus.sdPlugin
  if errorlevel 1 goto fehler
)

rem Service Control ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-service-control).
if exist ..\BullDeck-service-control\ServiceControl.csproj (
  echo Baue Plugin Service Control ...
  dotnet publish ..\BullDeck-service-control\ServiceControl.csproj -c Release -o bin\plugins\com.github.bullworks-at.servicecontrol.sdPlugin
  if errorlevel 1 goto fehler
)

rem Battery Status ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-Battery-Status).
if exist ..\BullDeck-Battery-Status\BatteryStatus.csproj (
  echo Baue Plugin Battery Status ...
  dotnet publish ..\BullDeck-Battery-Status\BatteryStatus.csproj -c Release -o bin\plugins\com.github.bullworks-at.batterystatus.sdPlugin
  if errorlevel 1 goto fehler
)

if not exist bin\gui\index.html (
  echo FEHLER: bin\gui\index.html fehlt nach dem Bauen.
  goto fehler
)
if not exist bin\config.json copy config.example.json bin\config.json >nul
if exist icons xcopy /e /i /y /q icons bin\icons >nul

echo.
echo Fertig. BullDeck wird gestartet ...
call "%~dp0start.bat"
exit /b 0

:fehler
echo.
echo Bauen fehlgeschlagen - siehe Meldungen oben.
pause
exit /b 1
