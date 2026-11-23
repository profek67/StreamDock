@echo off
setlocal
if not exist "%~dp0StreamDock.exe" (
    echo Build StreamDock first with python tools\build_windows.py
    pause
    exit /b 1
)
start "" "%~dp0StreamDock.exe"
