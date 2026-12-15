@echo off
setlocal
cd /d "%~dp0"
call Load-Icom7100-Defaults.cmd

echo === CWCopilot IC-7100 USB audio input probe ===
echo Automated receive-only test. PTT/TX/CW keying is unavailable.
echo Close JTDX first so it releases the IC-7100 COM port and audio input.
echo Exact frequency uses one tone check; automatic CW scan checks 21 points.
echo Total time is the selected recording duration plus the preparation time.
echo.

CWCopilot.Cli.exe doctor
echo.
CWCopilot.Cli.exe devices serial
echo.
CWCopilot.Cli.exe devices audio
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

set "INPUT_INDEX=%CWC_IC7100_AUDIO_INPUT%"
set /p "INPUT_INDEX=Enter the USB Audio CODEC input number [%INPUT_INDEX%]: "
if not defined INPUT_INDEX (
    echo Audio input was not specified.
    pause
    exit /b 2
)

set "DURATION="
set /p "DURATION=Enter capture duration in seconds or press Enter for 600 (10 minutes): "
if not defined DURATION set "DURATION=600"

set "TARGET_FREQUENCY=%CWC_LAST_RX_FREQUENCY%"
set /p "TARGET_FREQUENCY=Enter receive frequency [%TARGET_FREQUENCY%], or AUTO for CW scan: "

set "TARGET_ARGUMENTS="
if /I "%TARGET_FREQUENCY%"=="AUTO" set "TARGET_FREQUENCY="
if not defined TARGET_FREQUENCY goto run_probe
set "TARGET_MODE=%CWC_LAST_RX_MODE%"
set /p "TARGET_MODE=Enter receive mode [%TARGET_MODE%]: "
set "TARGET_ARGUMENTS=--frequency-hz %TARGET_FREQUENCY% --mode %TARGET_MODE%"

:run_probe
echo.
CWCopilot.Cli.exe radio receive-audio-probe ic7100 --port "%PORT%" --baud "%BAUD%" --input "%INPUT_INDEX%" --seconds "%DURATION%" %TARGET_ARGUMENTS%
set EXIT_CODE=%ERRORLEVEL%
if not %EXIT_CODE% EQU 0 goto probe_done
if defined TARGET_FREQUENCY CWCopilot.Cli.exe settings ic7100 set --port "%PORT%" --baud "%BAUD%" --input "%INPUT_INDEX%" --rx-frequency "%TARGET_FREQUENCY%" --rx-mode "%TARGET_MODE%" >nul
if not defined TARGET_FREQUENCY CWCopilot.Cli.exe settings ic7100 set --port "%PORT%" --baud "%BAUD%" --input "%INPUT_INDEX%" >nul

:probe_done

echo.
echo Automated receive audio probe exit code: %EXIT_CODE%
echo Observation has finished. The radio restore was attempted automatically.
echo Private CAT LOG, audio LOG, main WAV, and scan WAV are stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
