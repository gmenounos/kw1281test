@echo off
rem Launch the KW1281 GUI without a console window.
setlocal
cd /d "%~dp0"
start "" pythonw "%~dp0kw1281_gui.py"
if errorlevel 1 start "" python "%~dp0kw1281_gui.py"
endlocal
