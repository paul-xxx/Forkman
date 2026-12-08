@echo off
setlocal enabledelayedexpansion
rem WALKMAN port build helper.  ASCII only: cmd.exe cannot handle UTF-8 comments.
rem
rem   build.cmd test     - core + self-tests          (needs .NET 8 SDK)
rem   build.cmd win      - Windows player, Release    (needs .NET 8 SDK)
rem   build.cmd apk      - Android APK                (needs .NET 10 SDK + android workload)
rem   build.cmd release  - Windows release zip in Build\ (needs .NET 8 SDK)

set "ROOT=%~dp0"
set "DOTNET_CLI_TELEMETRY_OPTOUT=1"
set "DOTNET_NOLOGO=1"

if /I "%~1"=="test"    goto :test
if /I "%~1"=="win"     goto :win
if /I "%~1"=="apk"     goto :apk
if /I "%~1"=="release" goto :release
echo Usage: build.cmd test^|win^|apk^|release
goto :eof

:test
echo === core + self-tests (129 checks) ===
dotnet run --project "%ROOT%src\Walkman.Core.SelfTest\Walkman.Core.SelfTest.csproj" -c Release -p:NuGetAudit=false
if errorlevel 1 goto :err
goto :eof

:win
echo === Windows player, Release ===
dotnet build "%ROOT%src\Walkman.Player.Win\Walkman.Player.Win.csproj" -c Release -p:NuGetAudit=false
if errorlevel 1 goto :err
echo.
echo Run: %ROOT%src\Walkman.Player.Win\bin\Release\net8.0-windows\WalkmanPlayer.exe
goto :eof

:apk
echo === Android APK ===
rem The Android project targets net10.0-android36.0: it needs the .NET 10 SDK (the repository
rem root pins 8.0.410 in global.json, the project folder has its own global.json) and the
rem android workload:  dotnet workload install android
cd /d "%ROOT%src\Walkman.Player.Android"
if "%ANDROID_HOME%"=="" if "%ANDROID_SDK_ROOT%"=="" (
  if exist "D:\aiWorkFolder\AndroidDev\HaptiX\.android-sdk\platforms" (
    set "ANDROID_HOME=D:\aiWorkFolder\AndroidDev\HaptiX\.android-sdk"
    echo ANDROID_HOME was empty, using !ANDROID_HOME!
  )
)
if "%ANDROID_HOME%"=="" (
  echo ANDROID_HOME is not set. Install the Android SDK ^(platform 36 + Build-Tools^), then:
  echo     set ANDROID_HOME=C:\Users\^<you^>\AppData\Local\Android\Sdk
  goto :err
)
if "%JAVA_HOME%"=="" echo NOTE: JAVA_HOME is not set; .NET Android needs JDK 17. Example: set JAVA_HOME=C:\Program Files\Microsoft\jdk-17.0.10.7-hotspot
echo SDK selected here:
dotnet --version
if errorlevel 1 (
  echo No .NET 10 SDK found. Install it from https://dotnet.microsoft.com/download
  goto :err
)
dotnet build Walkman.Player.Android.csproj -c Release -p:NuGetAudit=false -p:AndroidSdkDirectory="%ANDROID_HOME%"
if errorlevel 1 (
  echo.
  echo If the error is NETSDK1139 / "android workload" - run once:
  echo     dotnet workload install android
  goto :err
)
for /r "bin\Release" %%f in (*-Signed.apk) do (
  copy /y "%%f" "%ROOT%Build\WALKMAN-0.1.0-alpha.1-android.apk" >nul
  echo APK copied to: %ROOT%Build\WALKMAN-0.1.0-alpha.1-android.apk
)
echo Build output: %CD%\bin\Release\
goto :eof

:release
echo === Windows release zip ===
powershell -ExecutionPolicy Bypass -File "%ROOT%tools\make-release.ps1"
if errorlevel 1 goto :err
goto :eof

:err
echo.
echo BUILD FAILED
exit /b 1
