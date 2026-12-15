@echo off
rem SETLOCAL is intentionally omitted so values return to the calling wizard.

set "CWC_IC7100_PORT="
set "CWC_IC7100_BAUD=19200"
set "CWC_IC7100_AUDIO_INPUT="
set "CWC_STATION_CALL="
set "CWC_LAST_RX_FREQUENCY="
set "CWC_LAST_RX_MODE=FM"
set "CWC_LAST_TX_FREQUENCY="

CWCopilot.Cli.exe settings ic7100 migrate >nul 2>nul
for /f "usebackq delims=" %%V in (`CWCopilot.Cli.exe settings ic7100 get port 2^>nul`) do set "CWC_IC7100_PORT=%%V"
for /f "usebackq delims=" %%V in (`CWCopilot.Cli.exe settings ic7100 get baud 2^>nul`) do set "CWC_IC7100_BAUD=%%V"
for /f "usebackq delims=" %%V in (`CWCopilot.Cli.exe settings ic7100 get audio-input 2^>nul`) do set "CWC_IC7100_AUDIO_INPUT=%%V"
for /f "usebackq delims=" %%V in (`CWCopilot.Cli.exe settings ic7100 get station-call 2^>nul`) do set "CWC_STATION_CALL=%%V"
for /f "usebackq delims=" %%V in (`CWCopilot.Cli.exe settings ic7100 get rx-frequency 2^>nul`) do set "CWC_LAST_RX_FREQUENCY=%%V"
for /f "usebackq delims=" %%V in (`CWCopilot.Cli.exe settings ic7100 get rx-mode 2^>nul`) do set "CWC_LAST_RX_MODE=%%V"
for /f "usebackq delims=" %%V in (`CWCopilot.Cli.exe settings ic7100 get tx-frequency 2^>nul`) do set "CWC_LAST_TX_FREQUENCY=%%V"
exit /b 0
