@echo off
setlocal
cd /d "%~dp0"
set "DOTNET_ROOT_X64=%~dp0.tools\dotnet"
set "DOTNET_ROOT=%DOTNET_ROOT_X64%"
set "NIGHTFRAME_EXE=%~dp0bin\Nightframe-Update\Streamer.exe"
if not exist "%NIGHTFRAME_EXE%" (
    echo Build Nightframe first by running run.ps1 from this folder.
    pause
    exit /b 1
)
start "" "%NIGHTFRAME_EXE%"
