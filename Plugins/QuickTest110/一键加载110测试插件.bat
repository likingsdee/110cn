@echo off
setlocal EnableExtensions
chcp 65001 >nul
cd /d "%~dp0"

set "CLIENT_DIR=C:\Games\110CN\110CN"
if not "%~1"=="" set "CLIENT_DIR=%~1"

if not exist "Work\latest-verified.txt" (
    echo [错误] 未找到已验证构建记录 Work\latest-verified.txt。
    echo 请先运行 BUILD.ps1 完成编译与自测。
    pause
    exit /b 1
)

set "RUN_DIR="
for /f "usebackq delims=" %%I in ("Work\latest-verified.txt") do if not defined RUN_DIR set "RUN_DIR=%%I"
set "LOADER=%RUN_DIR%\Loader\QuickTestLoader110.exe"
set "DLL=%RUN_DIR%\DNF110QuickTest.dll"

if not exist "%LOADER%" (
    echo [错误] 未找到加载器：%LOADER%
    pause
    exit /b 1
)
if not exist "%DLL%" (
    echo [错误] 未找到原生插件：%DLL%
    pause
    exit /b 1
)

echo ==================================================================
echo  110CN 本地测试插件一键加载（巴卡尔 / 副本自测专用）
echo  客户端目录：%CLIENT_DIR%
echo  插件 DLL  ：%DLL%
echo  安全模式  ：原位加载（不改动客户端目录任何文件）
echo ==================================================================
echo.

"%LOADER%" --client-dir "%CLIENT_DIR%" --dll "%DLL%" --in-place
set "RC=%ERRORLEVEL%"
echo.
if not "%RC%"=="0" (
    echo [提示] 加载器已退出，返回码=%RC%。如因权限不足请右键“以管理员身份运行”。
)
pause
exit /b %RC%
