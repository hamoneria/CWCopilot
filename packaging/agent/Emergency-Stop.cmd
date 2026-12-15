@echo off
setlocal
cd /d "%~dp0"

CWCopilot.Cli.exe agent stop
set EXIT_CODE=%ERRORLEVEL%

echo.
echo STOP exit code: %EXIT_CODE%
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
