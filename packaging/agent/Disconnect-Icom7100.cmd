@echo off
setlocal
cd /d "%~dp0"

CWCopilot.Cli.exe agent radio disconnect
set EXIT_CODE=%ERRORLEVEL%

echo.
echo Exit code: %EXIT_CODE%
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
