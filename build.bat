@echo off
chcp 65001 >nul
rem ============================================================
rem Wpfhw build script（纯 .NET）
rem
rem Usage:
rem   build.bat [Release|Debug] [all|self|fx-single|fx-full]
rem
rem   all       = build all three publish flavors (default)
rem   self      = self-contained single-file exe (no .NET needed)
rem   fx-single = framework-dependent single-file exe
rem   fx-full   = framework-dependent full directory
rem
rem The only requirement:
rem   - .NET 10 SDK (x64)
rem
rem 构建只需要 .NET SDK。
rem ============================================================
setlocal EnableDelayedExpansion

set "CONFIG=%~1"
if "!CONFIG!"=="" set "CONFIG=Release"
if /I not "!CONFIG!"=="Release" if /I not "!CONFIG!"=="Debug" (
    echo [ERROR] Unknown configuration: !CONFIG!
    echo Usage: build.bat [Release^|Debug] [all^|self^|fx-single^|fx-full]
    exit /b 1
)

set "MODE=%~2"
if "!MODE!"=="" set "MODE=all"
if /I not "!MODE!"=="all" if /I not "!MODE!"=="self" if /I not "!MODE!"=="fx-single" if /I not "!MODE!"=="fx-full" (
    echo [ERROR] Unknown publish mode: !MODE!
    echo Usage: build.bat [Release^|Debug] [all^|self^|fx-single^|fx-full]
    exit /b 1
)

set "MODES=!MODE!"
if /I "!MODE!"=="all" set "MODES=self fx-single fx-full"

set "ROOT=%~dp0"
if "!ROOT:~-1!"=="\" set "ROOT=!ROOT:~0,-1!"

echo =====================================
echo Build Wpfhw (!CONFIG! x64)
echo =====================================

rem ---------- Environment check ----------
where dotnet >nul 2>nul
if errorlevel 1 (
    echo [ERROR] dotnet command not found. .NET 10 SDK is required.
    echo   Download page: https://dotnet.microsoft.com/download/dotnet/10.0
    echo   Direct link:   https://aka.ms/dotnet/10.0/dotnet-sdk-win-x64.exe
    exit /b 1
)
dotnet --list-sdks 2>nul | findstr /r /c:"^10\." >nul
if errorlevel 1 (
    echo [ERROR] .NET 10 SDK not found. Installed SDKs:
    dotnet --list-sdks
    echo   Download page: https://dotnet.microsoft.com/download/dotnet/10.0
    echo   Direct link:   https://aka.ms/dotnet/10.0/dotnet-sdk-win-x64.exe
    exit /b 1
)

rem ---------- Publish WPF ----------
set "DIST=!ROOT!\dist\!CONFIG!"
if not exist "!DIST!" mkdir "!DIST!"

rem 旧版曾输出自包含目录，清理掉，避免和新的单文件产物混淆。
if exist "!DIST!\self-contained" (
    rmdir /s /q "!DIST!\self-contained"
    if exist "!DIST!\self-contained" (
        echo [ERROR] Cannot remove old "!DIST!\self-contained".
        echo   Close any running Wpfhw.exe from that folder and run build.bat again.
        pause
        exit /b 1
    )
)

for %%M in (!MODES!) do (
    call :publish_one %%M
    if errorlevel 1 goto :fail
)

echo.
echo =====================================
echo Build complete
echo =====================================
echo Publish root: !DIST!
if exist "!DIST!\self-contained-single\Wpfhw.exe" echo   self-contained single: !DIST!\self-contained-single\Wpfhw.exe
if exist "!DIST!\framework-single\Wpfhw.exe" echo   framework single:      !DIST!\framework-single\Wpfhw.exe
if exist "!DIST!\framework-full\Wpfhw.exe" echo   framework full:        !DIST!\framework-full\
echo.
echo Notes:
echo   - self-contained-single and framework-single are one Wpfhw.exe each.
echo   - framework-full is a folder: run Wpfhw.exe inside it.
echo   - framework-* outputs require .NET 10 Desktop Runtime x64 on the target:
echo     https://dotnet.microsoft.com/download/dotnet/10.0/runtime
echo     Direct link: https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe
echo   - single-file builds extract WebView2Loader.dll to TEMP on first run;
echo     if TEMP is blocked, use framework-full.
pause
endlocal
exit /b 0

:publish_one
set "FLAVOR=%~1"
set "OUT_NAME="
set "SELF=false"
set "SINGLE=false"
set "NATIVE=false"
if /I "!FLAVOR!"=="self" (
    set "OUT_NAME=self-contained-single"
    set "SELF=true"
    set "SINGLE=true"
    set "NATIVE=true"
)
if /I "!FLAVOR!"=="fx-single" (
    set "OUT_NAME=framework-single"
    set "SELF=false"
    set "SINGLE=true"
    set "NATIVE=true"
)
if /I "!FLAVOR!"=="fx-full" (
    set "OUT_NAME=framework-full"
    set "SELF=false"
    set "SINGLE=false"
    set "NATIVE=false"
)
if "!OUT_NAME!"=="" (
    echo [ERROR] Unknown publish flavor: !FLAVOR!
    exit /b 1
)

set "OUT_DIR=!DIST!\!OUT_NAME!"
if exist "!OUT_DIR!" (
    rmdir /s /q "!OUT_DIR!"
    if exist "!OUT_DIR!" (
        echo [ERROR] Cannot replace "!OUT_DIR!".
        echo   Close any running Wpfhw.exe from that folder and run build.bat again.
        exit /b 1
    )
)

echo.
echo --- Publishing !OUT_NAME! ---
dotnet publish "!ROOT!\wpfhw\wpfhw.csproj" -c !CONFIG! -r win-x64 --self-contained !SELF! -p:PublishSingleFile=!SINGLE! -p:IncludeNativeLibrariesForSelfExtract=!NATIVE! -p:DebugType=embedded -o "!OUT_DIR!" -v:minimal -nologo
if errorlevel 1 (
    call :cleanup_failed "!OUT_DIR!"
    exit /b 1
)

if not exist "!OUT_DIR!\Wpfhw.exe" (
    echo [ERROR] !OUT_DIR!\Wpfhw.exe was not generated.
    call :cleanup_failed "!OUT_DIR!"
    exit /b 1
)

exit /b 0

:cleanup_failed
set "FAILED_DIR=%~1"
if not exist "!FAILED_DIR!" exit /b 0
echo Cleaning failed output: !FAILED_DIR!
rmdir /s /q "!FAILED_DIR!" >nul 2>nul
if exist "!FAILED_DIR!" (
    echo [WARN] Could not fully remove "!FAILED_DIR!" — close any running Wpfhw.exe from it.
)
exit /b 0

:fail
echo.
echo Build failed.
pause
endlocal
exit /b 1


