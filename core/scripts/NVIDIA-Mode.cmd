@echo off
setlocal
set "MODE=%~1"
if "%MODE%"=="" set "MODE=Check"
set "QUIET_ARG="
if /I "%~2"=="Quiet" set "QUIET_ARG=-Quiet"
if /I "%~2"=="-Quiet" set "QUIET_ARG=-Quiet"
set "PS_EXE=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS_EXE%" set "PS_EXE=powershell.exe"
"%PS_EXE%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0Standard-NVIDIA.ps1" -Mode "%MODE%" %QUIET_ARG%
exit /b %ERRORLEVEL%
