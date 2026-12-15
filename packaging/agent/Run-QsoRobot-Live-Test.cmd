@echo off
setlocal
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-QsoRobot-Live-Test.ps1"
set EXIT_CODE=%ERRORLEVEL%

echo.
echo QSO-robot exit code: %EXIT_CODE%.
echo STOP and restore are requested before this command exits.
echo Metadata-only audit is stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
