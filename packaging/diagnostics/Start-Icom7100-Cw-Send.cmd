@echo off
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-Icom7100-Cw-Send.ps1"
exit /b %ERRORLEVEL%
