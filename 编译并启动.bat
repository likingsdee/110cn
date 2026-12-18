@echo off
setlocal
pushd "%~dp0"
if errorlevel 1 exit /b 1
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0Tool\Local-Run.ps1" -Mode BuildRun %*
set "entry_result=%errorlevel%"
if not "%entry_result%"=="0" if "%~1"=="" pause
popd
exit /b %entry_result%
