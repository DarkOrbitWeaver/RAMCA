@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0build.ps1" %*
set "result=%errorlevel%"
if not "%result%"=="0" echo Build failed. Exit code: %result%
pause
exit /b %result%
