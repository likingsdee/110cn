@echo off
setlocal
for %%I in ("%~dp0..\..") do set "entry_root=%%~fI\"
python "%entry_root%Tool\Watch-ClientProbe.py" %*
exit /b %errorlevel%
