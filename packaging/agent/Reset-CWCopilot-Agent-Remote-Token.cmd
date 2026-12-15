@echo off
setlocal
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-CWCopilot-Agent-Remote.ps1" -Reconfigure
set EXIT_CODE=%ERRORLEVEL%

echo.
echo CWCopilot Remote Agent stopped with exit code %EXIT_CODE%.
echo Logs are stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
