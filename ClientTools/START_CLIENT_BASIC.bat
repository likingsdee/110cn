@echo off
setlocal
call "%~dp0START_CLIENT.bat" -LauncherOnly %*
set "client_basic_exit=%errorlevel%"
if not "%client_basic_exit%"=="0" if "%~1"=="" pause
exit /b %client_basic_exit%
