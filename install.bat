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

rem Clean reinstall: stop any old service, compile the new agent to a
rem temporary exe, self-test it, then replace the old exe. Whatever
rem state a previous attempt left behind, this puts it right. The
rem existing config (token + password) is kept.
set "NEWEXE=%DIR%\LabControlAgent.new.exe"
rem Remove the old pre-rename service first. If it stays registered
rem with auto-start/recovery, Windows restarts the old agent, it
rem grabs port 8765 again (even after a reboot), and the new
rem service cannot start. Only the service registration is removed;
rem the old folder and config are left untouched.
call :removeold LabUnlock
call :removeold LabManager
rem Clean other leftovers an old install or a test run may have left
rem inside Windows: scheduled tasks, firewall rules and auto-run
rem registry entries that point at the old LabUnlock/LabManager
rem agent, plus any leftover old agent process. Only entries that
rem clearly belong to the old names are touched; the LabControl
rem service, config, token and SAS setting are never removed here.
call :cleanupold
sc query LabControl >nul 2>&1
if not errorlevel 1 (
  echo Stopping existing Lab Control service...
  sc stop LabControl >nul 2>&1
  for /L %%i in (1,1,10) do (
    sc query LabControl | findstr /C:"STOPPED" >nul 2>&1
    if errorlevel 1 timeout /t 1 /nobreak >nul
  )
)
taskkill /F /IM LabControlAgent.exe >nul 2>&1
taskkill /F /IM "LabControlAgent*.exe" >nul 2>&1
rem A leftover test/console agent (possibly under another exe name) can
rem keep holding port 8765 and answering the phone while the real
rem service cannot start. Find and close whoever holds the port.
call :freeport
timeout /t 1 /nobreak >nul

echo Compiling LabControlAgent.exe ...
"%CSC%" /nologo /target:exe /out:"%NEWEXE%" /r:System.ServiceProcess.dll /r:System.Security.dll "%SRC%LabControlAgent.cs"
if errorlevel 1 (
  echo Compile failed once - closing any locked file and retrying...
  taskkill /F /IM LabControlAgent.exe >nul 2>&1
  timeout /t 2 /nobreak >nul
  "%CSC%" /nologo /target:exe /out:"%NEWEXE%" /r:System.ServiceProcess.dll /r:System.Security.dll "%SRC%LabControlAgent.cs"
)
if errorlevel 1 (
  echo Compile failed. The old agent was left untouched.
  pause
  exit /b 1
)

"%NEWEXE%" --selftest
if %errorlevel% neq 0 (
  echo Self-test failed. The old agent was left untouched.
  del "%NEWEXE%" >nul 2>&1
  pause
  exit /b 1
)

move /Y "%NEWEXE%" "%EXE%" >nul
if errorlevel 1 (
  echo Could not replace the old exe. Restart the PC and run install.bat again.
  pause
  exit /b 1
)
echo New agent installed: %EXE%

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

rem Firewall: allow TCP 8765 only from the local subnet, set up before
rem the service starts so Windows does not pop up an "allow this app"
rem prompt. Remove rules from earlier installs under either name.
netsh advfirewall firewall delete rule name="LabControl" >nul 2>&1
netsh advfirewall firewall delete rule name="Lab Control" >nul 2>&1
netsh advfirewall firewall delete rule name="LabUnlock" >nul 2>&1
netsh advfirewall firewall delete rule name="Lab Unlock" >nul 2>&1
netsh advfirewall firewall delete rule name="LabManager" >nul 2>&1
netsh advfirewall firewall delete rule name="Lab Manager" >nul 2>&1
netsh advfirewall firewall add rule name="Lab Control" dir=in action=allow protocol=TCP localport=8765 remoteip=localsubnet profile=any >nul
if errorlevel 1 (
  echo WARNING: firewall rule could not be added. The phone may not
  echo reach this PC, and Windows may ask to allow the app.
) else (
  netsh advfirewall firewall show rule name="Lab Control" >nul 2>&1
  if errorlevel 1 (
    echo WARNING: firewall rule was not found after adding it.
  ) else (
    echo Firewall rule OK: TCP 8765 from the local network only.
  )
)

rem Restrict folder to SYSTEM + Administrators (config holds encrypted password).
icacls "%DIR%" /inheritance:r /grant "SYSTEM:(OI)(CI)F" "Administrators:(OI)(CI)F" >nul

rem (Re)create the service: auto start with Windows, restart itself
rem if it ever crashes.
sc query LabControl >nul 2>&1
if %errorlevel% equ 0 (
  sc stop LabControl >nul 2>&1
  timeout /t 2 /nobreak >nul
  sc delete LabControl >nul 2>&1
  for /L %%i in (1,1,10) do (
    sc query LabControl >nul 2>&1
    if not errorlevel 1 timeout /t 1 /nobreak >nul
  )
)
sc create LabControl binPath= "\"%EXE%\"" start= auto obj= LocalSystem DisplayName= "Lab Control Agent" >nul
if %errorlevel% neq 0 (
  echo Service creation failed. Restart the PC and run install.bat again.
  pause
  exit /b 1
)
sc description LabControl "Local-network control agent for the training lab (Lab Control)" >nul
sc failure LabControl reset= 86400 actions= restart/5000/restart/5000/restart/5000 >nul
sc failureflag LabControl 1 >nul 2>&1

rem Let the agent write startup failures to the Windows Event Log.
powershell -NoProfile -Command "if (-not [System.Diagnostics.EventLog]::SourceExists('LabControlAgent')) { New-EventLog -LogName Application -Source LabControlAgent }" >nul 2>&1

echo Starting Lab Control service...
call :freeport
sc start LabControl >nul 2>&1
call :waitrunning
if not defined RUNNING (
  echo Service did not start on the first try.
  echo Checking port 8765 for a leftover process and retrying once...
  call :freeport
  timeout /t 2 /nobreak >nul
  sc start LabControl >nul 2>&1
  call :waitrunning
)
if defined RUNNING (
  echo Service is RUNNING and will start automatically with Windows.
  netstat -an | findstr /C:":8765" | findstr /C:"LISTENING" >nul 2>&1
  if not errorlevel 1 (
    echo Port 8765 is listening. This PC is ready.
  ) else (
    echo WARNING: service is running but port 8765 is not listening yet.
    echo Wait a few seconds and check the app again.
  )
) else (
  echo ERROR: the Lab Control service did not start.
  sc query LabControl
  call :showfailure
  echo Restart the PC and run install.bat again as administrator.
  echo If it still fails, send a photo of this whole window.
  pause
  exit /b 1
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
exit /b 0

rem ---------------------------------------------------------------
rem :removeold - remove a pre-rename service (LabUnlock, or the
rem brief LabManager name) so it cannot auto-start or be restarted
rem by recovery and grab port 8765 again after a reboot. The old
rem folder/config under ProgramData is kept. A service whose
rem registered path does not mention the old name is left alone.
:removeold
sc query %~1 >nul 2>&1
if errorlevel 1 exit /b 0
sc qc %~1 | findstr /I /C:"%~1" >nul 2>&1
if errorlevel 1 (
  echo Found a service named %~1 but its path is not ours - leaving it alone.
  exit /b 0
)
echo Removing old %~1 service so it cannot restart and take port 8765...
sc config %~1 start= disabled >nul 2>&1
sc failure %~1 reset= 0 actions= "" >nul 2>&1
sc failureflag %~1 0 >nul 2>&1
sc stop %~1 >nul 2>&1
for /L %%i in (1,1,10) do (
  sc query %~1 | findstr /C:"STOPPED" >nul 2>&1
  if errorlevel 1 timeout /t 1 /nobreak >nul
)
taskkill /F /IM %~1Agent.exe >nul 2>&1
sc delete %~1 >nul 2>&1
for /L %%i in (1,1,10) do (
  sc query %~1 >nul 2>&1
  if not errorlevel 1 timeout /t 1 /nobreak >nul
)
sc query %~1 >nul 2>&1
if errorlevel 1 (
  echo Old %~1 service removed. Its old folder and config were kept.
) else (
  echo WARNING: old %~1 service is disabled but could not be fully
  echo removed yet. Restart the PC and run install.bat again.
)
exit /b 0

rem ---------------------------------------------------------------
rem :cleanupold - remove old-name leftovers inside Windows that a
rem previous install or test run may have left: scheduled tasks,
rem firewall rules and Run/RunOnce auto-run entries pointing at
rem the old LabUnlock/LabManager agent, and leftover old agent
rem processes (even if they are not holding the port right now).
rem Every removal is named on screen. Anything that does not
rem clearly mention the old names is left alone.
:cleanupold
taskkill /F /IM LabUnlockAgent.exe >nul 2>&1
taskkill /F /IM LabManagerAgent.exe >nul 2>&1
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "Get-ScheduledTask -ErrorAction SilentlyContinue | Where-Object {" ^
  "  $t = $_; $hit = $t.TaskName -match 'LabUnlock|LabManager|Lab Unlock|Lab Manager';" ^
  "  if (-not $hit) { foreach ($a in $t.Actions) {" ^
  "    if (($a.Execute + ' ' + $a.Arguments) -match 'LabUnlock|LabManager') { $hit = $true } } }" ^
  "  $hit } | ForEach-Object {" ^
  "  Write-Host ('Removing old scheduled task: ' + $_.TaskPath + $_.TaskName);" ^
  "  Unregister-ScheduledTask -TaskName $_.TaskName -TaskPath $_.TaskPath -Confirm:$false -ErrorAction SilentlyContinue }"
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "Get-NetFirewallRule -ErrorAction SilentlyContinue | Where-Object {" ^
  "  $_.DisplayName -match 'LabUnlock|LabManager|Lab Unlock|Lab Manager' } |" ^
  "  ForEach-Object { Write-Host ('Removing old firewall rule: ' + $_.DisplayName);" ^
  "    Remove-NetFirewallRule -Name $_.Name -ErrorAction SilentlyContinue };" ^
  "Get-NetFirewallApplicationFilter -ErrorAction SilentlyContinue | Where-Object {" ^
  "  $_.Program -match 'LabUnlockAgent|LabManagerAgent' } | ForEach-Object {" ^
  "  $rule = $_ | Get-NetFirewallRule -ErrorAction SilentlyContinue;" ^
  "  if ($rule) { Write-Host ('Removing old firewall rule for ' + $_.Program);" ^
  "    Remove-NetFirewallRule -Name $rule.Name -ErrorAction SilentlyContinue } }"
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "foreach ($key in @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'," ^
  "  'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce'," ^
  "  'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'," ^
  "  'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce')) {" ^
  "  $props = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue;" ^
  "  if (-not $props) { continue }" ^
  "  foreach ($prop in $props.PSObject.Properties) {" ^
  "    if ($prop.Name -like 'PS*') { continue }" ^
  "    if ([string]$prop.Value -match 'LabUnlock|LabManager') {" ^
  "      Write-Host ('Removing old auto-run entry: ' + $key + ' ' + $prop.Name);" ^
  "      Remove-ItemProperty -Path $key -Name $prop.Name -ErrorAction SilentlyContinue } } }"
exit /b 0

rem ---------------------------------------------------------------
rem :freeport - close any process listening on TCP 8765. A leftover
rem console/test agent holding the port makes the service fail to
rem start (port already in use) while lock/unlock still seem to work
rem through the leftover process. The holder is named on screen
rem before it is closed. System (PID 4) is never touched.
:freeport
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$conns = Get-NetTCPConnection -LocalPort 8765 -State Listen -ErrorAction SilentlyContinue;" ^
  "foreach ($ownerPid in ($conns | Select-Object -ExpandProperty OwningProcess -Unique)) {" ^
  "  if ($ownerPid -le 4) { continue }" ^
  "  $proc = Get-Process -Id $ownerPid -ErrorAction SilentlyContinue;" ^
  "  if (-not $proc) { continue }" ^
  "  $path = ''; try { $path = $proc.Path } catch {}" ^
  "  Write-Host ('Port 8765 is held by ' + $proc.ProcessName + ' (PID ' + $ownerPid + ') ' + $path + ' - closing it so the service can start...');" ^
  "  Stop-Process -Id $ownerPid -Force -ErrorAction SilentlyContinue }"
exit /b 0

rem :waitrunning - wait up to 15 seconds for the service to report
rem RUNNING. Sets RUNNING=1 on success, leaves it undefined otherwise.
:waitrunning
set "RUNNING="
for /L %%i in (1,1,15) do (
  if not defined RUNNING (
    sc query LabControl | findstr /C:"RUNNING" >nul 2>&1
    if not errorlevel 1 set "RUNNING=1"
    if not defined RUNNING timeout /t 1 /nobreak >nul
  )
)
exit /b 0

rem :showfailure - diagnostics when the service will not start: who
rem holds port 8765, the agent log tail, and recent Event Log errors.
rem Kept outside any if-block because the PowerShell lines contain
rem parentheses, which break cmd block parsing.
:showfailure
echo --- Who is holding port 8765 now? ---
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "$conns = Get-NetTCPConnection -LocalPort 8765 -State Listen -ErrorAction SilentlyContinue;" ^
  "if (-not $conns) { Write-Host 'Nobody is listening on port 8765.' }" ^
  "foreach ($c in $conns) { $ownerPid = $c.OwningProcess;" ^
  "  $proc = Get-Process -Id $ownerPid -ErrorAction SilentlyContinue;" ^
  "  $path = ''; try { $path = $proc.Path } catch {}" ^
  "  Write-Host ('Port 8765 held by ' + $proc.ProcessName + ' (PID ' + $ownerPid + ') ' + $path) }"
echo --- Last lines of the agent log ---
powershell -NoProfile -Command "if (Test-Path '%DIR%\agent.log') { Get-Content '%DIR%\agent.log' -Tail 15 } else { Write-Host 'No agent.log file was created.' }"
echo --- Windows Event Log, last 10 minutes ---
powershell -NoProfile -Command "Get-WinEvent -FilterHashtable @{LogName='Application'; ProviderName='LabControlAgent'; StartTime=(Get-Date).AddMinutes(-10)} -MaxEvents 3 -ErrorAction SilentlyContinue | Format-List TimeCreated, Id, Message"
powershell -NoProfile -Command "Get-WinEvent -FilterHashtable @{LogName='System'; ProviderName='Service Control Manager'; StartTime=(Get-Date).AddMinutes(-10)} -MaxEvents 5 -ErrorAction SilentlyContinue | Format-List TimeCreated, Id, Message"
exit /b 0
