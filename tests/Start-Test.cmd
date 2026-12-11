@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Run-LocalTest.ps1"
set "RESULT=%ERRORLEVEL%"
echo.
echo Submit WelfareAudit-TestResult.json
pause
exit /b %RESULT%
