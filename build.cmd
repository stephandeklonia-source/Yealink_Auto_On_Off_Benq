@echo off
rem Builds BenQPower.exe with the csc.exe that ships with .NET Framework 4.x.
rem No Visual Studio or SDK required. Output: bin\BenQPower.exe
setlocal
cd /d "%~dp0"
if not exist bin mkdir bin

%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /optimize+ /out:bin\BenQPower.exe /r:System.Windows.Forms.dll /r:System.Runtime.Serialization.dll src\*.cs
if errorlevel 1 (
  echo Build FAILED.
  exit /b 1
)

if not exist bin\config.json (
  copy /y config.sample.json bin\config.json >nul
  echo Created bin\config.json from config.sample.json - edit displayHost before use.
)
echo Build OK: bin\BenQPower.exe
endlocal
