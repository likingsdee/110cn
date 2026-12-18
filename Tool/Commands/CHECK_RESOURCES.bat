@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0..\..\Tool\Check-Resources.ps1" %*
set "resource_exit=%errorlevel%"
if "%~1"=="" "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "if(-not [Console]::IsOutputRedirected -and -not [Console]::IsInputRedirected){[Console]::WriteLine('Press Enter to close this resource check window.');[void][Console]::ReadLine()}"
exit /b %resource_exit%
