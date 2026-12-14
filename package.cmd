@echo off
setlocal
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Package.ps1" %*
set "result=%ERRORLEVEL%"
echo.
if "%result%"=="0" echo Package completed.
if not "%result%"=="0" echo Package failed with exit code %result%.
pause
exit /b %result%
