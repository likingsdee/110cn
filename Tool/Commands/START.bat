@echo off
setlocal
for %%I in ("%~dp0..\..") do set "entry_root=%%~fI\"
pushd "%entry_root%"
if errorlevel 1 exit /b 1
call "%entry_root%Tool\Commands\START_SERVER.bat" %*
set "entry_result=%errorlevel%"
popd
exit /b %entry_result%
