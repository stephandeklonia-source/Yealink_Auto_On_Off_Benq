@echo off
rem Converts an MP4 into a frame zip for the no-signal app (power-on intro).
rem Usage: tools\mp4-to-frames.cmd intro.mp4 bin\intro.zip [width height fps quality]
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set WM=%WINDIR%\System32\WinMetadata
set EXE=%TEMP%\BenQPower_Mp4ToFrames.exe
"%FW%\csc.exe" /nologo /out:"%EXE%" /r:System.Drawing.dll /r:System.IO.Compression.dll ^
  /r:System.IO.Compression.FileSystem.dll /r:"%FW%\System.Runtime.dll" /r:"%FW%\System.Threading.Tasks.dll" ^
  /r:"%FW%\System.Runtime.WindowsRuntime.dll" /r:"%FW%\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  /r:"%WM%\Windows.Foundation.winmd" /r:"%WM%\Windows.Media.winmd" /r:"%WM%\Windows.Storage.winmd" ^
  /r:"%WM%\Windows.Graphics.winmd" "%~dp0Mp4ToFrames.cs" || exit /b 1
"%EXE%" %*
