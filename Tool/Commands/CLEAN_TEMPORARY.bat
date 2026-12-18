@echo off
setlocal
for %%I in ("%~dp0..\..") do set "entry_root=%%~fI\"
pushd "%entry_root%"
if errorlevel 1 exit /b 1
if "%~1"=="" (
  "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%entry_root%Tool\Clean-TemporaryArtifacts.ps1" -Interactive
) else (
  "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%entry_root%Tool\Clean-TemporaryArtifacts.ps1" %*
)
set "entry_result=%errorlevel%"
if "%~1"=="" pause
popd
exit /b %entry_result%
