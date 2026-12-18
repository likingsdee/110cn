@echo off
setlocal
set "task_root=%~dp0"
pushd "%task_root%"
if errorlevel 1 exit /b 1
dotnet "artifacts\bin\Serve100.Host\release\Serve100.Host.dll" --root "%task_root%." --check-inputs %*
set "entry_result=%errorlevel%"
popd
exit /b %entry_result%
