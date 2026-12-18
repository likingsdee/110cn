@echo off
setlocal
set "CONFIG_DIR=%~dp0..\..\Server\config"
if exist "%CONFIG_DIR%\local.json" (
    echo Existing local.json was preserved.
    echo "%CONFIG_DIR%\local.json"
    exit /b 0
)
if not exist "%CONFIG_DIR%\local.example.json" (
    echo ERROR: Missing config template in "%CONFIG_DIR%".
    exit /b 1
)
copy /b "%CONFIG_DIR%\local.example.json" "%CONFIG_DIR%\local.json" >nul
if errorlevel 1 (
    echo ERROR: Failed to create local.json.
    exit /b 1
)
echo CREATED: "%CONFIG_DIR%\local.json"
echo Place server resources in Server\Data, or edit their paths in local.json.
echo Server startup does not need a local client or launcher.
echo See Docs\Setup.md for configuration instructions.
exit /b 0
