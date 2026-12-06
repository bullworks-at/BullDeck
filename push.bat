@echo off
chcp 65001 >nul
setlocal EnableExtensions
rem ---------------------------------------------------------------
rem  push.bat - lokale Änderungen dieses Repositorys auf GitHub hochladen
rem  (nur hochladen, holt nichts von GitHub)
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

rem --- Gibt es etwas hochzuladen?
set "CHANGES="
for /f "delims=" %%L in ('call "%GIT%" status --porcelain') do set "CHANGES=1"
set "AHEAD=0"
for /f %%N in ('call "%GIT%" rev-list --count "@{u}..HEAD" 2^>nul') do set "AHEAD=%%N"

if not defined CHANGES if "%AHEAD%"=="0" (
  echo Keine Änderungen - alles ist schon auf GitHub.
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
  goto :ende
)

if defined CHANGES (
  set "MSG="
  set /p "MSG=Kurze Beschreibung der Änderung: "
  call :commit || goto :fehler
)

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
goto :ende

:commit
rem Beschreibung über eine Datei übergeben, damit Sonderzeichen wie " & ! nicht stören
setlocal EnableDelayedExpansion
if not defined MSG set "MSG=Änderungen vom %DATE% %TIME:~0,5%"
set "MSGFILE=%TEMP%\bulldeck-commit-%RANDOM%.txt"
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
