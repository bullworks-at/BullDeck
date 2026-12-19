@echo off
rem ============================================================================
rem  BullDeck aus dem lokal gebauten Stand in E:\bullworks-at\BullDeck-Projekte\BullDeck\bin
rem  in den Unterordner "BullDeck" neben dieser Datei kopieren – zum Testen auf einem
rem  zweiten PC (Ordner z. B. per USB-Stick mitnehmen). Die Datei kann ueberall liegen;
rem  kopiert wird immer aus dem Entwicklungsordner unten (REPO).
rem
rem  Kopiert wird nur, was fuer den Betrieb noetig ist:
rem    BullDeck.exe, BullDeckHost.exe, gui\, config.example.json, Plugins (ohne .pdb),
rem    auf Wunsch ADB und Icons, dazu starten.bat und beenden.bat.
rem  Nie kopiert: config.json (eigene Tasten, Home-Assistant-Zugang), Sicherungen,
rem    bulldeck-data (Protokolle, Plugin-Einstellungen), *.pdb.
rem  Am Zielrechner startet BullDeck damit leer.
rem ============================================================================
setlocal
chcp 65001 >nul
set "REPO=E:\bullworks-at\BullDeck-Projekte\BullDeck"
set "SRC=%REPO%\bin"
set "DST=%~dp0BullDeck"
if not exist "%REPO%\build.bat" (
  echo Der Entwicklungsordner %REPO% wurde nicht gefunden.
  pause
  exit /b 1
)
if /i "%DST%"=="%REPO%\BullDeck" echo Ziel: Unterordner BullDeck im Entwicklungsordner.

rem --- Gebauter Stand vorhanden? Sonst zuerst bauen
if not exist "%SRC%\BullDeckHost.exe" (
  echo Es gibt noch keinen gebauten Stand – build.bat wird ausgeführt ...
  call "%REPO%\build.bat"
  if not exist "%SRC%\BullDeckHost.exe" (
    echo Bauen fehlgeschlagen.
    pause
    exit /b 1
  )
)
choice /c JN /m "Vorher neu bauen (build.bat)"
if not errorlevel 2 (
  call "%REPO%\build.bat"
)

rem --- Laeuft eine Kopie aus dem Zielordner? Dann beenden (sonst sind Dateien gesperrt)
if exist "%DST%\beenden.bat" call "%DST%\beenden.bat"

echo.
echo Kopiere nach %DST% ...
if not exist "%DST%" mkdir "%DST%"
rem Portabel: config.json, Plugins und Daten bleiben in diesem Ordner (nicht in %%LocalAppData%%\BullDeck)
if not exist "%DST%\portable.txt" (echo BullDeck laeuft portabel: Daten liegen in diesem Ordner.)> "%DST%\portable.txt"

rem Programm (nur die Dateien direkt in bin\, keine eigenen Daten)
for %%F in (BullDeck.exe BullDeckHost.exe config.example.json) do (
  if exist "%SRC%\%%F" copy /y "%SRC%\%%F" "%DST%\" >nul
)
rem Laufzeit-Dateien, falls der Build sie nicht in die .exe packt
for %%E in (dll json) do (
  for %%F in ("%SRC%\*.%%E") do (
    if /i not "%%~nxF"=="config.json" if /i not "%%~nxF"=="config.example.json" (
      echo %%~nxF | findstr /i /b "config-sicherung soundcontrol-tasten" >nul || copy /y "%%F" "%DST%\" >nul
    )
  )
)
robocopy "%SRC%\gui" "%DST%\gui" /mir /njh /njs /ndl /nfl /np >nul

rem Plugins ohne Debug-Dateien und ohne Protokolle
choice /c JN /m "Plugins mitkopieren"
if not errorlevel 2 (
  robocopy "%SRC%\plugins" "%DST%\plugins" /mir /xf *.pdb *.log /xd logs /njh /njs /ndl /nfl /np >nul
)

if exist "%SRC%\adb\adb.exe" (
  choice /c JN /m "ADB für Tablets am USB-Kabel mitkopieren"
  if not errorlevel 2 robocopy "%SRC%\adb" "%DST%\adb" /mir /njh /njs /ndl /nfl /np >nul
)

if exist "%SRC%\icons" (
  echo.
  echo Achtung: Im Ordner icons liegen auch Icons von Microsoft und Autodesk.
  echo Nur auf einen eigenen Rechner kopieren, nicht weitergeben.
  choice /c JN /d N /t 30 /m "Icons mitkopieren"
  if not errorlevel 2 robocopy "%SRC%\icons" "%DST%\icons" /e /njh /njs /ndl /nfl /np >nul
)

copy /y "%REPO%\beenden.bat" "%DST%\" >nul

rem starten.bat fuer den Zielrechner: prueft .NET 10, beendet die fifine-Software, startet BullDeck
> "%DST%\starten.bat" (
  echo @echo off
  echo rem BullDeck starten. Braucht die .NET-Laufzeit 10 ^(x64^).
  echo dotnet --list-runtimes 2^>nul ^| findstr /r /c:"Microsoft.NETCore.App 1[0-9]\." ^>nul
  echo if errorlevel 1 ^(
  echo   echo Die .NET-Laufzeit 10 fehlt. Bitte installieren: https://dotnet.microsoft.com/download/dotnet/10.0
  echo   start "" https://dotnet.microsoft.com/download/dotnet/10.0
  echo   pause
  echo   exit /b 1
  echo ^)
  echo tasklist /fi "IMAGENAME eq fifine*" 2^>nul ^| find /i "fifine" ^>nul
  echo if not errorlevel 1 taskkill /f /t /fi "IMAGENAME eq fifine*" ^>nul 2^>^&1
  echo start "" "%%~dp0BullDeck.exe"
)

echo.
echo Fertig. Den Ordner
echo   %DST%
echo auf den Test-PC kopieren und dort starten.bat ausführen.
echo BullDeck startet dort ohne Tasten; config.json wird beim ersten Start angelegt.
echo.
pause
