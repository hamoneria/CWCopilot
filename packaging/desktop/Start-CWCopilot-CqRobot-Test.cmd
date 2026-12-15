@echo off
setlocal
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "%~dp0Invoke-CWCopilot-CqRobot-Desktop.ps1"
exit /b %ERRORLEVEL%
