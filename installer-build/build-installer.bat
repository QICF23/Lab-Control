@echo off
rem Builds LabControlSetup.exe with the Lab Control icon (administrator shield)
rem and the requireAdministrator manifest. Run on Windows, in the folder that
rem contains LabControlSetup.cs, LabControlAgent.cs, LabControlSetup.ico and
rem app.manifest. Uses the .NET Framework 4.x C# compiler that ships with Windows.
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo csc.exe not found. Install the .NET Framework 4.x developer pack.
  pause
  exit /b 1
)

"%CSC%" /nologo /target:winexe /out:LabControlSetup.exe ^
  /win32icon:LabControlSetup.ico ^
  /win32manifest:app.manifest ^
  /r:System.ServiceProcess.dll /r:System.Security.dll ^
  /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll ^
  /resource:LabControlAgent.cs,LabControlAgent.cs ^
  LabControlSetup.cs
if errorlevel 1 (
  echo Build failed. Nothing was written.
  pause
  exit /b 1
)
echo Built LabControlSetup.exe
echo Next: sign it and create LabControlSetup.exe.sig (see docs\release-7.4.0-checklist.md).
pause
endlocal
