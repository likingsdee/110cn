@echo off
setlocal
for %%I in ("%~dp0..\..") do set "entry_root=%%~fI\"
pushd "%entry_root%"
if errorlevel 1 exit /b 1
set "entry_max_args=10"
if /i "%~1"=="-Action" set "entry_max_args=11"
call :validateArgumentCount %*
set "entry_result=%errorlevel%"
if not "%entry_result%"=="0" goto completed
if "%~1"=="" goto defaultStart
if /i "%~1"=="-Action" shift
set "entry_action=%~1"
shift
if /i "%entry_action%"=="Start" goto start
if /i "%entry_action%"=="Stop" goto stop
if /i "%entry_action%"=="Build" goto build
if /i "%entry_action%"=="Test" goto test
echo Use MANAGE.bat [Start^|Stop^|Build^|Test] [operation arguments]. 1>&2
set "entry_result=2"
goto completed
:defaultStart
call "%entry_root%Tool\Commands\START.bat"
set "entry_result=%errorlevel%"
goto completed
:start
call "%entry_root%Tool\Commands\START.bat" %1 %2 %3 %4 %5 %6 %7 %8 %9
set "entry_result=%errorlevel%"
goto completed
:stop
call "%entry_root%Tool\Commands\STOP.bat" %1 %2 %3 %4 %5 %6 %7 %8 %9
set "entry_result=%errorlevel%"
goto completed
:build
call "%entry_root%Tool\Commands\BUILD.bat" %1 %2 %3 %4 %5 %6 %7 %8 %9
set "entry_result=%errorlevel%"
goto completed
:test
call "%entry_root%Tool\Commands\TEST.bat" %1 %2 %3 %4 %5 %6 %7 %8 %9
set "entry_result=%errorlevel%"
:completed
popd
exit /b %entry_result%
:validateArgumentCount
set "entry_count=0"
:countNextArgument
if "%~1"=="" exit /b 0
set /a entry_count+=1 >nul
if %entry_count% GTR %entry_max_args% goto tooManyArguments
shift
goto countNextArgument
:tooManyArguments
echo MANAGE accepts up to nine operation arguments; use the direct operation BAT for more. 1>&2
exit /b 2
