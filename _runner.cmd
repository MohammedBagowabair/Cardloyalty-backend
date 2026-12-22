@echo off
rem Starts the local task runner (see scripts\runner.ps1). Keep the window open.
cd /d "%~dp0"
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\runner.ps1"
pause
