@echo off
setlocal
title Lab Control - change token / password

net session >nul 2>&1
if %errorlevel% neq 0 (
  echo Please right-click setup-again.bat and choose "Run as administrator".
  pause
  exit /b 1
)

set "DIR=C:\ProgramData\LabControl"
set "EXE=%DIR%\LabControlAgent.exe"
set "CFG=%DIR%\config.txt"

if not exist "%EXE%" (
  echo Lab Control is not installed yet. Run install.bat first.
  pause
  exit /b 1
)

sc stop LabControl >nul 2>&1
timeout /t 2 /nobreak >nul
"%EXE%" --setup "%CFG%"
icacls "%DIR%" /inheritance:r /grant "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" >nul
sc start LabControl >nul
echo Done. Service restarted with the new token/password.
pause
endlocal
