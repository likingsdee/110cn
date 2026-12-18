@echo off
setlocal
pushd "%~dp0"
if errorlevel 1 exit /b 1
call "%~dp0Tool\Commands\PUBLISH.bat" %*
set "entry_result=%errorlevel%"
if "%~1"=="" pause
popd
exit /b %entry_result%
