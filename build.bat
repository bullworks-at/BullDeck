@echo off
cd /d "%~dp0"
echo Beende laufendes BullDeck (sonst sind die Dateien gesperrt) ...
taskkill /im BullDeckHost.exe /f >nul 2>&1
taskkill /im TeamsControl.exe /f >nul 2>&1
rem Programme der Vorgaengerversion "fdeck"
taskkill /im fdeck.exe /f >nul 2>&1
taskkill /im fdeck-teams.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul

call :aufraeumen

echo Baue BullDeckHost.exe (Deck, Plugins, Schnittstelle) ...
dotnet publish src\BullDeckHost.csproj -c Release -o bin
if errorlevel 1 goto fehler
echo Baue BullDeck.exe (Oberflaeche) ...
dotnet publish gui-app\BullDeck.csproj -c Release -o bin
if errorlevel 1 goto fehler

rem Teams Control ist ein eigenes Repository (github.com/bullworks-at/teams-control).
rem Liegt es in plugins\teams, wird es gleich mitgebaut.
if exist plugins\teams\TeamsControl.csproj (
  echo Baue Plugin Teams Control ...
  dotnet publish plugins\teams\TeamsControl.csproj -c Release -o bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin
  if errorlevel 1 goto fehler
  if not exist bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin\manifest.json (
    echo FEHLER: bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin\manifest.json fehlt nach dem Bauen.
    goto fehler
  )
)

if not exist bin\gui\index.html (
  echo FEHLER: bin\gui\index.html fehlt nach dem Bauen.
  goto fehler
)
if not exist bin\config.json copy config.example.json bin\config.json >nul
if exist icons xcopy /e /i /y /q icons bin\icons >nul

for %%D in (bin\com.fdeck.teams.sdPlugin bin\plugins\com.fdeck.teams.sdPlugin bin\plugins\at.redtaurus.teamscontrol.sdPlugin bin\plugins\io.github.bullworks-at.teamscontrol.sdPlugin) do (
  if exist %%D (
    echo HINWEIS: Altes Teams-Plugin %%D gefunden - bitte loeschen.
    echo          Es heisst jetzt "Teams Control" und liegt in bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin.
  )
)
echo.
echo Fertig. Starten mit: bin\BullDeck.exe
pause
exit /b 0

:fehler
echo.
echo Bauen fehlgeschlagen - siehe Meldungen oben.
pause
exit /b 1

rem Dateien der Vorgaengerversion "fdeck", die nicht mehr gebraucht werden.
rem Die Einstellungen (bin\fdeck-data) uebernimmt BullDeck beim ersten Start selbst.
:aufraeumen
for %%F in (src\Fdeck.csproj gui-app\FdeckGui.csproj plugins\teams\TeamsPlugin.csproj fdeck.ico src\TeamsClient.cs src\TeamsUia.cs src\Uia.cs src\Warning.cs bin\fdeck.exe bin\fdeck.pdb bin\fdeck-gui.exe bin\fdeck-gui.pdb) do (
  if exist %%F (
    echo Entferne alte Datei %%F
    del /q %%F
  )
)
for %%D in (src\obj src\bin gui-app\obj gui-app\bin plugins\teams\obj plugins\teams\bin icons\teams) do (
  if exist %%D rd /s /q %%D
)
exit /b 0
