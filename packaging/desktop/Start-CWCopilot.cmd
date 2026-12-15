@echo off
setlocal
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-CWCopilot-Desktop.ps1"
set EXIT_CODE=%ERRORLEVEL%

if not "%EXIT_CODE%"=="0" (
  echo.
  echo CWCopilot could not start. See local\diagnostics and the Agent window.
  echo Press any key to close this window.
  pause >nul
)

exit /b %EXIT_CODE%
