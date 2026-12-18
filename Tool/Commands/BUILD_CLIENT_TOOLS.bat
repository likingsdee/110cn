@echo off
setlocal
for %%I in ("%~dp0..\..") do set "entry_root=%%~fI\"
pushd "%entry_root%"
if errorlevel 1 exit /b 1
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%entry_root%Tool\Build-ClientTools.ps1" %*
set "entry_result=%errorlevel%"
popd
exit /b %entry_result%
