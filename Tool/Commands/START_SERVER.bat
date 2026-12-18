@echo off
setlocal
for %%I in ("%~dp0..\..") do set "entry_root=%%~fI\"
pushd "%entry_root%"
if errorlevel 1 exit /b 1
if exist "%entry_root%Tool\Start-Source.ps1" (
    "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%entry_root%Tool\Start-Source.ps1" %*
) else (
    call "%entry_root%Server\START_SERVER.bat" %*
)
set "entry_result=%errorlevel%"
if not "%entry_result%"=="0" (
    echo Server startup failed. Source startup requires .NET 10 SDK. Matching Data resources are included in the complete repository. Read the error above and README.md.
    if "%~1"=="" "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -Command "if(-not [Console]::IsOutputRedirected -and -not [Console]::IsInputRedirected){[Console]::WriteLine('Press Enter to close this error window.');[void][Console]::ReadLine()}"
)
popd
exit /b %entry_result%
