@echo off
REM Im laufenden Teams-Meeting doppelklicken. Ergebnis: bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin\teams-probe.log
cd /d "%~dp0bin\plugins\com.github.bullworks-at.teamscontrol.sdPlugin"
TeamsControl.exe probe --menu
pause
