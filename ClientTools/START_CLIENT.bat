@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Start-Client.ps1" %*
set "client_exit=%errorlevel%"
if not "%client_exit%"=="0" (
    echo Client startup failed. Read the error above. Any created logs are under client-start\runtime\logs.
    if "%~1"=="" pause
)
exit /b %client_exit%
