@echo off
setlocal
if exist "%~dp0client-launch.local.json" (
    echo Existing client-launch.local.json was preserved.
    exit /b 0
)
if not exist "%~dp0client-launch.example.json" (
    echo ERROR: Missing client-launch.example.json beside this script.
    if "%~1"=="" pause
    exit /b 1
)
copy /b "%~dp0client-launch.example.json" "%~dp0client-launch.local.json" >nul
if errorlevel 1 exit /b 1
echo CREATED: "%~dp0client-launch.local.json"
echo Edit the launcher path and supported server address if necessary.
exit /b 0
