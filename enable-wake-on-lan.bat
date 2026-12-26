@echo off
:: Lab Control - Enable Wake-on-LAN (just power-on) on this PC
:: Run as Administrator. This turns on every Windows-side setting that
:: lets the phone switch this PC on with a magic packet.
:: Note: if the PC still does not wake, enable "Wake on LAN" /
:: "Power On by PCI-E" in the BIOS setup as well (cannot be done from Windows).

net session >nul 2>&1
if %errorlevel% neq 0 (
  echo Please right-click this file and choose "Run as administrator".
  pause
  exit /b 1
)

echo Enabling Wake-on-LAN settings...

:: 1. Turn off Fast Startup (it blocks wake from shutdown on many PCs)
reg add "HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power" /v HiberbootEnabled /t REG_DWORD /d 0 /f >nul
powercfg /hibernate off >nul 2>&1

:: 2. Network adapter: wake on magic packet + pattern match,
::    and do not let Windows switch the adapter off to save power
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "Get-NetAdapter -Physical | ForEach-Object { $n = $_.Name;" ^
  "  foreach ($p in @('Wake on Magic Packet','Wake on pattern match','Wake on Magic Packet from power off state')) {" ^
  "    try { Set-NetAdapterAdvancedProperty -Name $n -DisplayName $p -DisplayValue 'Enabled' -ErrorAction Stop } catch {} }" ^
  "  try { Disable-NetAdapterPowerManagement -Name $n -ErrorAction Stop } catch {} }"

:: 3. Allow this device to wake the computer (all physical adapters)
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "Get-CimInstance Win32_NetworkAdapter -Filter 'PhysicalAdapter=True' | ForEach-Object {" ^
  "  $id = $_.PNPDeviceID;" ^
  "  Get-CimInstance -Namespace root\wmi -ClassName MSPower_DeviceWakeEnable -ErrorAction SilentlyContinue |" ^
  "    Where-Object { $_.InstanceName -like ('*' + $id + '*') } |" ^
  "    ForEach-Object { $_ | Set-CimInstance -Property @{Enable=$true} -ErrorAction SilentlyContinue } }"

echo.
echo Done. Shut the PC down and try switching it on from the Lab Control app.
echo If it does not wake, also enable Wake on LAN in the BIOS setup,
echo and keep the LAN cable plugged in (Wi-Fi wake from shutdown rarely works).
pause
