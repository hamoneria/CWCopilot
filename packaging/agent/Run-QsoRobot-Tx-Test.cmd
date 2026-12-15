@echo off
setlocal
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-QsoRobot-Tx-Test.ps1"
set EXIT_CODE=%ERRORLEVEL%

echo.
echo Test exit code: %EXIT_CODE%.
echo Agent performs STOP and restore before this command exits.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
