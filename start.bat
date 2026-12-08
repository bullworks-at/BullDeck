@echo off
rem Die Original-Software "fifine Control Deck" greift ebenfalls auf das Deck zu und
rem ueberschreibt sonst die Tastenbilder. Laeuft sie, wird sie vor dem Start beendet.
tasklist /fi "IMAGENAME eq fifine*" 2>nul | find /i "fifine" >nul
if not errorlevel 1 (
  echo Beende "fifine Control Deck" ...
  taskkill /f /t /fi "IMAGENAME eq fifine*" >nul 2>&1
  timeout /t 1 /nobreak >nul
)
start "" "%~dp0bin\BullDeck.exe"
