@echo off
setlocal
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File "%~dp0Start-Game.ps1" %*
set "game_result=%errorlevel%"
if not "%game_result%"=="0" pause
exit /b %game_result%
