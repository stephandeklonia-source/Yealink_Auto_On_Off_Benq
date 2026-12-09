@echo off
rem Builds bin\nosignal.apk (BenQPower no-signal overlay for the RM5501K).
rem Needs the Android SDK (build-tools + a platform) and a JDK, e.g. from
rem Android Studio. Override with ANDROID_HOME and JAVA_HOME.
setlocal enabledelayedexpansion
cd /d "%~dp0"

set SDK=%ANDROID_HOME%
if "%SDK%"=="" set SDK=%LOCALAPPDATA%\Android\Sdk
if not exist "%SDK%\build-tools" (echo Android SDK not found: %SDK% & exit /b 1)

set JDK=%JAVA_HOME%
if "%JDK%"=="" set JDK=%ProgramFiles%\Android\Android Studio\jbr
if not exist "%JDK%\bin\javac.exe" (echo JDK not found: %JDK% & exit /b 1)
rem d8 and apksigner are Java tools started via JAVA_HOME.
set JAVA_HOME=%JDK%
set PATH=%JDK%\bin;%PATH%

for /f "delims=" %%d in ('dir /b /ad /o:n "%SDK%\build-tools"') do set BT=%SDK%\build-tools\%%d
set PLATFORM=
for /f "delims=" %%d in ('dir /b /ad /o:n "%SDK%\platforms"') do if exist "%SDK%\platforms\%%d\android.jar" set PLATFORM=%SDK%\platforms\%%d
if "%PLATFORM%"=="" (echo No Android platform with android.jar in %SDK%\platforms & exit /b 1)
set ANDROID_JAR=%PLATFORM%\android.jar
echo Using %BT% and %ANDROID_JAR%

set OBJ=%~dp0obj
set OUT=%~dp0..\..\bin
if exist "%OBJ%" rmdir /s /q "%OBJ%"
mkdir "%OBJ%\classes" "%OBJ%\dex"
if not exist "%OUT%" mkdir "%OUT%"

"%BT%\aapt2.exe" link --manifest AndroidManifest.xml -I "%ANDROID_JAR%" -o "%OBJ%\unsigned.apk" ^
  --min-sdk-version 21 --target-sdk-version 22 || exit /b 1

dir /s /b src\*.java > "%OBJ%\sources.txt"
"%JDK%\bin\javac.exe" -nowarn -Xlint:-options -source 8 -target 8 -encoding UTF-8 -cp "%ANDROID_JAR%" ^
  -d "%OBJ%\classes" @"%OBJ%\sources.txt" || exit /b 1

dir /s /b "%OBJ%\classes\*.class" > "%OBJ%\classes.txt"
rem d8 and apksigner run as jars: their .bat wrappers break on a PATH with "(x86)".
"%JDK%\bin\java.exe" -cp "%BT%\lib\d8.jar" com.android.tools.r8.D8 --release --min-api 21 --lib "%ANDROID_JAR%" ^
  --output "%OBJ%\dex" @"%OBJ%\classes.txt" || exit /b 1

"%JDK%\bin\jar.exe" ufM "%OBJ%\unsigned.apk" -C "%OBJ%\dex" classes.dex || exit /b 1
"%BT%\zipalign.exe" -f 4 "%OBJ%\unsigned.apk" "%OBJ%\aligned.apk" || exit /b 1

rem One signing key per build PC. A display with the app signed by another
rem key gets it reinstalled by BenQPower (uninstall + install).
set KS=%USERPROFILE%\.benqpower\nosignal.keystore
if not exist "%KS%" (
  if not exist "%USERPROFILE%\.benqpower" mkdir "%USERPROFILE%\.benqpower"
  "%JDK%\bin\keytool.exe" -genkeypair -keystore "%KS%" -storepass benqpower -keypass benqpower ^
    -alias nosignal -keyalg RSA -keysize 2048 -validity 10000 -dname "CN=BenQPower No Signal" || exit /b 1
)
"%JDK%\bin\java.exe" --enable-native-access=ALL-UNNAMED -jar "%BT%\lib\apksigner.jar" sign --ks "%KS%" --ks-pass pass:benqpower --key-pass pass:benqpower ^
  --min-sdk-version 21 --v4-signing-enabled false --out "%OUT%\nosignal.apk" "%OBJ%\aligned.apk" || exit /b 1

rmdir /s /q "%OBJ%"
echo Build OK: bin\nosignal.apk
