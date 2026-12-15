@echo off
setlocal
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-CWCopilot-Web-Remote.ps1"
set EXIT_CODE=%ERRORLEVEL%

if not "%EXIT_CODE%"=="0" (
  echo.
  echo Remote CWCopilot Web could not start. Check the network tunnel and local\diagnostics.
  echo Press any key to close this window.
  pause >nul
)

exit /b %EXIT_CODE%
