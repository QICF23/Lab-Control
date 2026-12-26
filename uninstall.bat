@echo off
setlocal
title Lab Control uninstaller

net session >nul 2>&1
if %errorlevel% neq 0 (
  echo Please right-click uninstall.bat and choose "Run as administrator".
  pause
  exit /b 1
)

sc stop LabControl >nul 2>&1
timeout /t 2 /nobreak >nul
sc delete LabControl >nul 2>&1
netsh advfirewall firewall delete rule name="Lab Control" >nul 2>&1
netsh advfirewall firewall delete rule name="LabControl" >nul 2>&1
reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System" /v SoftwareSASGeneration /f >nul 2>&1

echo Service, firewall rule and SAS setting removed.
echo Files in C:\ProgramData\LabControl were kept (config + log).
echo Delete that folder manually if you want everything gone.
pause
endlocal
