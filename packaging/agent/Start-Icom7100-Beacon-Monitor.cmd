@echo off
setlocal
cd /d "%~dp0"

echo === CWCopilot Agent: 144.550 MHz FM beacon monitor ===
echo Agent will configure RX, open the saved USB audio input and decode CW.
echo TX and PTT remain unavailable.
echo.

CWCopilot.Cli.exe agent radio connect
if errorlevel 1 goto :failed

CWCopilot.Cli.exe agent radio configure --frequency-hz 144550000 --mode Fm --filter 1 --squelch 0
if errorlevel 1 goto :failed

CWCopilot.Cli.exe agent audio start
if errorlevel 1 goto :failed

echo.
echo Monitoring Agent events. Decoded CW will appear here and in the Agent log.
echo Press Ctrl+C to close this viewer, then run Stop-Icom7100-Beacon-Monitor.cmd.
echo.
CWCopilot.Cli.exe agent watch
exit /b %ERRORLEVEL%

:failed
set EXIT_CODE=%ERRORLEVEL%
CWCopilot.Cli.exe agent stop >nul 2>nul
set STOP_EXIT=%ERRORLEVEL%
echo.
echo Startup failed with exit code %EXIT_CODE%.
echo Automatic restore/STOP exit code: %STOP_EXIT%.
echo If restore failed, run Emergency-Stop.cmd once more and keep the Agent log.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
