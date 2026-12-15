@echo off
setlocal
cd /d "%~dp0"

echo === CWCopilot Agent: QSO-robot TX test capability ===
echo This special Agent process can accept a separately armed robot TX test.
echo Normal Start-CWCopilot-Agent.cmd always keeps automatic TX disabled.
echo STOP remains available without an operator lease.
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Invoke-CWCopilot-Agent.ps1" -EnableQsoRobotTest
set EXIT_CODE=%ERRORLEVEL%

echo.
echo CWCopilot Agent stopped with exit code %EXIT_CODE%.
echo The private log is stored in local\diagnostics.
echo Press any key to close this window.
pause >nul
exit /b %EXIT_CODE%
