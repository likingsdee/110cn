@echo off
setlocal
for %%I in ("%~dp0..\..") do set "task_root=%%~fI\"
pushd "%task_root%"
if errorlevel 1 exit /b 1
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%task_root%Tool\Capture-Frames.ps1" -Mode Network %*
set "task_exit=%errorlevel%"
popd
exit /b %task_exit%
