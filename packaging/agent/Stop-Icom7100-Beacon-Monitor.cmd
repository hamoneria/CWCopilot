@echo off
setlocal
cd /d "%~dp0"

echo === Stop beacon monitor and restore IC-7100 ===
echo.

CWCopilot.Cli.exe agent audio stop
set AUDIO_EXIT=%ERRORLEVEL%
CWCopilot.Cli.exe agent radio disconnect
set RADIO_EXIT=%ERRORLEVEL%

set EXIT_CODE=%AUDIO_EXIT%
if not %RADIO_EXIT% EQU 0 set EXIT_CODE=%RADIO_EXIT%

echo.
echo Audio stop exit code: %AUDIO_EXIT%
echo Radio restore/disconnect exit code: %RADIO_EXIT%
echo Agent log is stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
