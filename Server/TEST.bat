@echo off
setlocal
set "task_root=%~dp0"
pushd "%task_root%"
if errorlevel 1 exit /b 1
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%task_root%Tool\Test-Source.ps1" -Root "%task_root%." %*
set "taskExit=%errorlevel%"
popd
exit /b %taskExit%
