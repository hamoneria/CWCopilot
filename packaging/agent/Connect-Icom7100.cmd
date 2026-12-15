@echo off
setlocal
cd /d "%~dp0"

echo === Connect IC-7100 to CWCopilot Agent ===
echo This test reads CAT state only. TX and PTT are unavailable.
echo Close JTDX and any other program that uses the radio COM port.
echo.

CWCopilot.Cli.exe agent radio connect
set EXIT_CODE=%ERRORLEVEL%

echo.
echo Exit code: %EXIT_CODE%
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
