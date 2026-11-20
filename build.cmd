@echo off
rem Builds with the csc.exe that ships with .NET Framework 4.x.
rem No Visual Studio or SDK required.
rem Output:
rem   bin\BenQPower.exe       the background app
rem   bin\BenQPowerSetup.exe  setup wizard (BenQPower.exe embedded, single file)
setlocal
cd /d "%~dp0"
if not exist bin mkdir bin
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Runtime.Serialization.dll

"%CSC%" /nologo /target:winexe /optimize+ /out:bin\BenQPower.exe %REFS% /main:BenQPower.Program src\*.cs
if errorlevel 1 goto failed

"%CSC%" /nologo /target:winexe /optimize+ /out:bin\BenQPowerSetup.exe %REFS% /main:BenQPower.Setup.SetupProgram /win32manifest:setup\setup.manifest /resource:bin\BenQPower.exe,BenQPower.exe src\*.cs setup\*.cs
if errorlevel 1 goto failed

if not exist bin\config.json (
  copy /y config.sample.json bin\config.json >nul
  echo Created bin\config.json from config.sample.json - edit displayHost before use.
)
echo Build OK: bin\BenQPower.exe, bin\BenQPowerSetup.exe
exit /b 0

:failed
echo Build FAILED.
exit /b 1
