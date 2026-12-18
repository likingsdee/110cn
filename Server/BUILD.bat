@echo off
setlocal
set "task_root=%~dp0"
pushd "%task_root%"
if errorlevel 1 exit /b 1
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%task_root%Tool\BuildIdentity.ps1" -Mode Capture -Root "%task_root%." -Output "%task_root%artifacts\build\pending-identity.json"
if errorlevel 1 goto failed
dotnet build "%task_root%Serve100.Next.slnx" --configuration Release --nologo -p:FrameworkBuildIdentityFile="%task_root%artifacts\build\pending-identity.json" %*
set "taskExit=%errorlevel%"
if not "%taskExit%"=="0" goto completed
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%task_root%Tool\BuildIdentity.ps1" -Mode Verify -Root "%task_root%." -SnapshotPath "%task_root%artifacts\build\pending-identity.json" -Output "%task_root%artifacts\bin\Serve100.Tests\release\build-verified.json"
set "taskExit=%errorlevel%"
if not "%taskExit%"=="0" goto completed
copy /y "%task_root%artifacts\build\pending-identity.json" "%task_root%artifacts\build\identity.json" >nul
set "taskExit=%errorlevel%"
:completed
popd
exit /b %taskExit%
:failed
popd
exit /b 1
