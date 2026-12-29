@echo off
setlocal
title Lab Control installer

net session >nul 2>&1
if %errorlevel% neq 0 (
  echo Please right-click install.bat and choose "Run as administrator".
  pause
  exit /b 1
)

set "SRC=%~dp0"
set "DIR=C:\ProgramData\LabControl"
set "EXE=%DIR%\LabControlAgent.exe"
set "CFG=%DIR%\config.txt"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo .NET Framework compiler not found. Enable .NET Framework 4.x in Windows Features.
  pause
  exit /b 1
)

if not exist "%DIR%" mkdir "%DIR%"

rem Shared folder for phone <-> PC file sharing (app Files button).
if not exist "C:\Users\Public\LabControlFiles" mkdir "C:\Users\Public\LabControlFiles"

rem If a previous install is running, its exe file is locked and the
rem compiler cannot overwrite it (error CS0016). Stop it first.
sc query LabControl >nul 2>&1
if not errorlevel 1 (
  echo Stopping existing Lab Control service...
  sc stop LabControl >nul 2>&1
  timeout /t 3 /nobreak >nul
)
taskkill /F /IM LabControlAgent.exe >nul 2>&1
timeout /t 1 /nobreak >nul

echo Compiling LabControlAgent.exe ...
"%CSC%" /nologo /target:exe /out:"%EXE%" /r:System.ServiceProcess.dll /r:System.Security.dll "%SRC%LabControlAgent.cs"
if errorlevel 1 (
  echo Compile failed once - closing any locked file and retrying...
  taskkill /F /IM LabControlAgent.exe >nul 2>&1
  timeout /t 2 /nobreak >nul
  "%CSC%" /nologo /target:exe /out:"%EXE%" /r:System.ServiceProcess.dll /r:System.Security.dll "%SRC%LabControlAgent.cs"
)
if errorlevel 1 (
  echo Compile failed.
  pause
  exit /b 1
)

"%EXE%" --selftest
if %errorlevel% neq 0 (
  echo Self-test failed.
  pause
  exit /b 1
)

if exist "%CFG%" (
  echo Existing config found - keeping token and password.
  echo To change them later, run setup-again.bat as administrator.
) else (
  "%EXE%" --setup "%CFG%"
  if %errorlevel% neq 0 (
    echo Setup failed.
    pause
    exit /b 1
  )
)

rem Allow the service/helper to show the sign-in screen (Ctrl+Alt+Del / SAS).
reg add "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System" /v SoftwareSASGeneration /t REG_DWORD /d 3 /f >nul

rem Firewall: allow TCP 8765 only from the local subnet.
netsh advfirewall firewall delete rule name="LabControl" >nul 2>&1
netsh advfirewall firewall add rule name="Lab Control" dir=in action=allow protocol=TCP localport=8765 remoteip=localsubnet profile=any >nul

rem Restrict folder to SYSTEM + Administrators (config holds encrypted password).
icacls "%DIR%" /inheritance:r /grant "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" >nul

rem (Re)create the service.
sc query LabControl >nul 2>&1
if %errorlevel% equ 0 (
  sc stop LabControl >nul 2>&1
  timeout /t 2 /nobreak >nul
  sc delete LabControl >nul 2>&1
  timeout /t 2 /nobreak >nul
)
sc create LabControl binPath= "\"%EXE%\"" start= auto obj= LocalSystem DisplayName= "Lab Control Agent" >nul
if %errorlevel% neq 0 (
  echo Service creation failed.
  pause
  exit /b 1
)
sc description LabControl "Local-network control agent for the training lab (Lab Control)" >nul
sc failure LabControl reset= 86400 actions= restart/5000/restart/5000/restart/5000 >nul
sc start LabControl >nul
timeout /t 2 /nobreak >nul
sc query LabControl | findstr /C:"RUNNING" >nul
if %errorlevel% equ 0 (
  echo Service is RUNNING.
) else (
  echo WARNING: service did not start. Check %DIR%\agent.log
)


rem Wake-on-LAN: turn on every Windows-side setting that lets the phone
rem switch this PC on with a magic packet. A failed step only warns,
rem it never stops the install. BIOS Wake on LAN may still be needed.
echo Enabling Wake-on-LAN settings...
reg add "HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power" /v HiberbootEnabled /t REG_DWORD /d 0 /f >nul 2>&1
if errorlevel 1 echo WARNING: could not turn off Fast Startup in the registry.
powercfg /hibernate off >nul 2>&1
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "Get-NetAdapter -Physical | ForEach-Object { $n = $_.Name;" ^
  "  foreach ($p in @('Wake on Magic Packet','Wake on pattern match','Wake on Magic Packet from power off state')) {" ^
  "    try { Set-NetAdapterAdvancedProperty -Name $n -DisplayName $p -DisplayValue 'Enabled' -ErrorAction Stop } catch {} }" ^
  "  try { Disable-NetAdapterPowerManagement -Name $n -ErrorAction Stop } catch {} }"
if errorlevel 1 echo WARNING: network adapter wake settings could not all be set.
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "Get-CimInstance Win32_NetworkAdapter -Filter 'PhysicalAdapter=True' | ForEach-Object {" ^
  "  $id = $_.PNPDeviceID;" ^
  "  Get-CimInstance -Namespace root\wmi -ClassName MSPower_DeviceWakeEnable -ErrorAction SilentlyContinue |" ^
  "    Where-Object { $_.InstanceName -like ('*' + $id + '*') } |" ^
  "    ForEach-Object { $_ | Set-CimInstance -Property @{Enable=$true} -ErrorAction SilentlyContinue } }"
if errorlevel 1 echo WARNING: allow-wake setting could not be set for every adapter.
echo Wake-on-LAN settings done. If the PC still does not wake, enable
echo Wake on LAN in the BIOS setup and keep the LAN cable plugged in.

echo.
echo This PC's IP addresses:
ipconfig | findstr /C:"IPv4"
echo.
echo On the phone (same Wi-Fi) open the Lab Control app,
echo enter the token, then tap Discover to add this PC.
echo.
pause
endlocal
