@echo off
cd /d "%~dp0"
echo Beende laufendes BullDeck (sonst sind die Dateien gesperrt) ...
taskkill /im BullDeckHost.exe /f >nul 2>&1
taskkill /im TeamsControl.exe /f >nul 2>&1
taskkill /im FusionIcons.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul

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

rem Fusion Icons ist ebenfalls ein eigenes Repository (github.com/bullworks-at/BullDeck-fusion-icons).
if exist ..\BullDeck-fusion-icons\FusionIcons.csproj (
  echo Baue Plugin Fusion Icons ...
  dotnet publish ..\BullDeck-fusion-icons\FusionIcons.csproj -c Release -o bin\plugins\com.github.bullworks-at.fusionicons.sdPlugin
  if errorlevel 1 goto fehler
)

if not exist bin\gui\index.html (
  echo FEHLER: bin\gui\index.html fehlt nach dem Bauen.
  goto fehler
)
if not exist bin\config.json copy config.example.json bin\config.json >nul
if exist icons xcopy /e /i /y /q icons bin\icons >nul

echo.
echo Fertig. Starten mit: bin\BullDeck.exe
pause
exit /b 0

:fehler
echo.
echo Bauen fehlgeschlagen - siehe Meldungen oben.
pause
exit /b 1
