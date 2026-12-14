@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Build.ps1" %*
set "result=%ERRORLEVEL%"
echo.
if "%result%"=="0" echo Build completed.
if not "%result%"=="0" echo Build failed with exit code %result%.
pause
exit /b %result%
