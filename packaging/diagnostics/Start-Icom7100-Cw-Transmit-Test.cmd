@echo off
setlocal
cd /d "%~dp0"
call Load-Icom7100-Defaults.cmd

echo ================================================================
echo WARNING: THIS TEST TRANSMITS A REAL CW SIGNAL ON THE AIR.
echo ================================================================
echo Before continuing:
echo   1. Connect a dummy load or a suitable antenna.
echo   2. Disable or disconnect any external power amplifier.
echo   3. Choose a clear frequency permitted by your license.
echo   4. Close JTDX and every application using the IC-7100 COM port.
echo.
echo CWCopilot will use CW mode, 15 WPM, and RF power raw level 13/255.
echo It will send: VVV DE YOUR_CALL TEST
echo It will then send CW STOP and restore every changed setting.
echo Ctrl+C requests STOP and restoration.
echo.

set "CONFIRM="
set /p "CONFIRM=Type TRANSMIT to authorize real RF transmission: "
if /I not "%CONFIRM%"=="TRANSMIT" (
    echo Transmission was not authorized. Nothing was sent.
    pause
    exit /b 2
)

set "PORT=%CWC_IC7100_PORT%"
set /p "PORT=Enter the IC-7100 COM port [%PORT%]: "
if not defined PORT exit /b 2

set "BAUD=%CWC_IC7100_BAUD%"
set /p "BAUD=Enter CI-V baud rate [%BAUD%]: "

set "CALLSIGN=%CWC_STATION_CALL%"
set /p "CALLSIGN=Enter your station callsign [%CALLSIGN%]: "
if not defined CALLSIGN exit /b 2

set "FREQUENCY=%CWC_LAST_TX_FREQUENCY%"
set /p "FREQUENCY=Enter a clear and licensed CW frequency in Hz [%FREQUENCY%]: "
if not defined FREQUENCY exit /b 2

echo.
echo FINAL CHECK: amplifier disabled, frequency clear, antenna or dummy load ready.
set "FINAL_CONFIRM="
set /p "FINAL_CONFIRM=Type TRANSMIT again to start: "
if /I not "%FINAL_CONFIRM%"=="TRANSMIT" (
    echo Transmission cancelled. Nothing was sent.
    pause
    exit /b 2
)

echo.
CWCopilot.Cli.exe radio transmit-test ic7100 --port "%PORT%" --baud "%BAUD%" --frequency-hz "%FREQUENCY%" --station-call "%CALLSIGN%" --wpm 15 --confirm RF_TX_AUTHORIZED
set EXIT_CODE=%ERRORLEVEL%
if %EXIT_CODE% EQU 0 CWCopilot.Cli.exe settings ic7100 set --port "%PORT%" --baud "%BAUD%" --station-call "%CALLSIGN%" --tx-frequency "%FREQUENCY%" >nul

echo.
echo Transmit test exit code: %EXIT_CODE%
echo The private report is stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
