@echo off
setlocal
cd /d "%~dp0"
call Load-Icom7100-Defaults.cmd

echo === CWCopilot IC-7100 streaming receive monitor ===
echo Receive only. PTT, TX, and CW keying are unavailable.
echo Close JTDX first so it releases the COM port and audio input.
echo Decoded messages are printed while monitoring is active.
echo.

CWCopilot.Cli.exe doctor
echo.
CWCopilot.Cli.exe devices serial
echo.
CWCopilot.Cli.exe devices audio
echo.

set "PORT=%CWC_IC7100_PORT%"
set /p "PORT=Enter the IC-7100 COM port [%PORT%]: "
if not defined PORT exit /b 2

set "BAUD=%CWC_IC7100_BAUD%"
set /p "BAUD=Enter CI-V baud rate [%BAUD%]: "

set "INPUT_INDEX=%CWC_IC7100_AUDIO_INPUT%"
set /p "INPUT_INDEX=Enter the USB Audio CODEC input number [%INPUT_INDEX%]: "
if not defined INPUT_INDEX exit /b 2

set "FREQUENCY=%CWC_LAST_RX_FREQUENCY%"
set /p "FREQUENCY=Enter exact receive frequency in Hz [%FREQUENCY%]: "
if not defined FREQUENCY exit /b 2

set "MODE=%CWC_LAST_RX_MODE%"
set /p "MODE=Enter receive mode [%MODE%]: "

set "DURATION="
set /p "DURATION=Enter duration in seconds or press Enter for 600: "
if not defined DURATION set "DURATION=600"

echo.
CWCopilot.Cli.exe radio monitor ic7100 --port "%PORT%" --baud "%BAUD%" --input "%INPUT_INDEX%" --frequency-hz "%FREQUENCY%" --mode "%MODE%" --seconds "%DURATION%"
set EXIT_CODE=%ERRORLEVEL%
if %EXIT_CODE% EQU 0 CWCopilot.Cli.exe settings ic7100 set --port "%PORT%" --baud "%BAUD%" --input "%INPUT_INDEX%" --rx-frequency "%FREQUENCY%" --rx-mode "%MODE%" >nul

echo.
echo Streaming monitor exit code: %EXIT_CODE%
echo Private monitor logs are stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
