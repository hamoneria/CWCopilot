@echo off
setlocal
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-CWCopilot-Agent.ps1"
set EXIT_CODE=%ERRORLEVEL%

echo.
echo CWCopilot Agent stopped with exit code %EXIT_CODE%.
echo The log is stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
