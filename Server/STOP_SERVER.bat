@echo off
setlocal
set "task_root=%~dp0"
pushd "%task_root%"
if errorlevel 1 exit /b 1
dotnet "artifacts\bin\Serve100.Host\release\Serve100.Host.dll" --request-stop --root "%task_root%." %*
set "taskExit=%errorlevel%"
popd
exit /b %taskExit%
