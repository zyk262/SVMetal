@echo off
setlocal
set "MODE=Check"
if not "%~1"=="" (
  set "MODE="
  for %%M in (Check Enum Validate Clock Replay Surface WSI Firmware Guest) do if /I "%~1"=="%%M" set "MODE=%%M"
)
if not defined MODE exit /b 2
set "QUIET_ARG="
set "VIS_ARG="
if /I "%~2"=="Quiet" if /I not "%MODE%"=="Guest" (
  set "QUIET_ARG=-Quiet"
  set "VIS_ARG=-WindowStyle Hidden"
)
if /I "%~2"=="-Quiet" if /I not "%MODE%"=="Guest" (
  set "QUIET_ARG=-Quiet"
  set "VIS_ARG=-WindowStyle Hidden"
)
set "SVMETAL_STD_PS1=%~dp0Standard-NVIDIA.ps1"
"%SystemRoot%\System32\runas.exe" /trustlevel:0x20000 "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe -NoProfile %VIS_ARG% -ExecutionPolicy Bypass -Command & $env:SVMETAL_STD_PS1 -Mode %MODE% %QUIET_ARG%"
exit /b %ERRORLEVEL%
