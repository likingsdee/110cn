@echo off
setlocal
set "task_root=%~dp0"
pushd "%task_root%"
if errorlevel 1 exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%task_root%Tool\Launch-Client.ps1" -Root "%task_root%." %*
set "entry_result=%errorlevel%"
popd
exit /b %entry_result%
