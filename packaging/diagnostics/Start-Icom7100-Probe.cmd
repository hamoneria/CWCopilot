@echo off
setlocal
cd /d "%~dp0"
call Load-Icom7100-Defaults.cmd

echo === CWCopilot IC-7100 read-only hardware probe ===
echo PTT/TX is unavailable. Serial DTR and RTS are disabled.
echo.

CWCopilot.Cli.exe doctor
echo.
CWCopilot.Cli.exe devices serial
echo.

set "PORT=%CWC_IC7100_PORT%"
set /p "PORT=Enter the IC-7100 COM port [%PORT%]: "
if not defined PORT (
    echo COM port was not specified.
    pause
    exit /b 2
)

set "BAUD=%CWC_IC7100_BAUD%"
set /p "BAUD=Enter CI-V baud rate [%BAUD%]: "

echo.
CWCopilot.Cli.exe radio probe ic7100 --port "%PORT%" --baud "%BAUD%"
set EXIT_CODE=%ERRORLEVEL%
if %EXIT_CODE% EQU 0 CWCopilot.Cli.exe settings ic7100 set --port "%PORT%" --baud "%BAUD%" >nul

echo.
echo Probe exit code: %EXIT_CODE%
echo Reports are stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
