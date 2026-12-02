@echo off
chcp 65001 >nul
rem ============================================================
rem Wpfhw build script（纯 .NET）
rem
rem Usage:
rem   build.bat [Release|Debug] [all|fx-single|self-single|self-full]
rem
rem   all         = build the three requested flavors (default)
rem   fx-single   = framework-dependent single exe
rem   self-single = self-contained single exe
rem   self-full   = self-contained full directory
rem
rem The only requirement:
rem   - .NET 10 SDK (x64)
rem
rem 打包流程：先发布到暂存目录，校验后再整理成品。
rem   - 单 exe 形态只保留 Wpfhw.exe；
rem   - 完整目录形态把整个发布目录移到成品目录。
rem ============================================================
setlocal EnableDelayedExpansion

set "CONFIG=%~1"
if "!CONFIG!"=="" set "CONFIG=Release"
if /I not "!CONFIG!"=="Release" if /I not "!CONFIG!"=="Debug" (
    echo [ERROR] Unknown configuration: !CONFIG!
    echo Usage: build.bat [Release^|Debug] [all^|fx-single^|self-single^|self-full]
    exit /b 1
)

set "MODE=%~2"
if "!MODE!"=="" set "MODE=all"
if /I not "!MODE!"=="all" if /I not "!MODE!"=="fx-single" if /I not "!MODE!"=="self-single" if /I not "!MODE!"=="self-full" (
    echo [ERROR] Unknown publish mode: !MODE!
    echo Usage: build.bat [Release^|Debug] [all^|fx-single^|self-single^|self-full]
    exit /b 1
)

set "MODES=!MODE!"
if /I "!MODE!"=="all" set "MODES=fx-single self-single self-full"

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
dotnet --list-sdks 2>nul | findstr /b /c:"10." >nul
if errorlevel 1 (
    echo [ERROR] .NET 10 SDK not found. Installed SDKs:
    dotnet --list-sdks
    echo   Download page: https://dotnet.microsoft.com/download/dotnet/10.0
    echo   Direct link:   https://aka.ms/dotnet/10.0/dotnet-sdk-win-x64.exe
    exit /b 1
)

rem ---------- Publish ----------
set "DIST=!ROOT!\dist\!CONFIG!"
if not exist "!DIST!" mkdir "!DIST!"
set "STAGE=!DIST!\.publish"

rem 旧版产出过 framework-full，现在只需要三种形态，清掉避免混淆。
if exist "!DIST!\framework-full" rmdir /s /q "!DIST!\framework-full" >nul 2>nul

for %%M in (!MODES!) do (
    call :build_one %%M
    if errorlevel 1 goto :fail
)

echo.
echo =====================================
echo Build complete
echo =====================================
echo Publish root: !DIST!
if exist "!DIST!\self-contained\Wpfhw.exe" echo   self-contained full: !DIST!\self-contained\
if exist "!DIST!\self-contained-single\Wpfhw.exe" echo   self-contained single: !DIST!\self-contained-single\Wpfhw.exe
if exist "!DIST!\framework-single\Wpfhw.exe" echo   framework single: !DIST!\framework-single\Wpfhw.exe
echo.
echo Notes:
echo   - self-contained is a folder: run Wpfhw.exe inside it; no .NET needed.
echo   - self-contained-single is one exe, no .NET needed; it extracts native
echo     libraries to a per-user writable folder on first launch.
echo   - framework-single is one exe and needs .NET 10 Desktop Runtime x64.
echo   - framework-single embeds WebView2Loader.dll and releases it on first login.
echo   - .NET runtime download:
echo     https://dotnet.microsoft.com/download/dotnet/10.0/runtime
pause
endlocal
exit /b 0

:build_one
set "FLAVOR=%~1"
set "OUT_NAME="
set "SELF=false"
set "SINGLE=false"
set "EMBED_WPF=false"
set "EXE_ONLY=false"
if /I "!FLAVOR!"=="fx-single" (
    set "OUT_NAME=framework-single"
    set "SELF=false"
    set "SINGLE=true"
    set "EXE_ONLY=true"
)
if /I "!FLAVOR!"=="self-single" (
    set "OUT_NAME=self-contained-single"
    set "SELF=true"
    set "SINGLE=true"
    set "EMBED_WPF=true"
    set "EXE_ONLY=true"
)
if /I "!FLAVOR!"=="self-full" (
    set "OUT_NAME=self-contained"
    set "SELF=true"
    set "SINGLE=false"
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
if exist "!STAGE!" rmdir /s /q "!STAGE!" >nul 2>nul

echo.
echo --- Publishing !OUT_NAME! ---
dotnet publish "!ROOT!\wpfhw\wpfhw.csproj" -c !CONFIG! -r win-x64 --self-contained !SELF! -p:PublishSingleFile=!SINGLE! -p:IncludeNativeLibrariesForSelfExtract=false -p:EmbedWpfNative=!EMBED_WPF! -p:DebugType=embedded -o "!STAGE!" -v:minimal -nologo
if errorlevel 1 (
    call :cleanup_failed "!STAGE!"
    exit /b 1
)

if not exist "!STAGE!\Wpfhw.exe" (
    echo [ERROR] Wpfhw.exe was not generated for !OUT_NAME!.
    call :cleanup_failed "!STAGE!"
    exit /b 1
)

if /I "!EXE_ONLY!"=="true" (
    rem 单 exe 形态：WebView2Loader 和 WPF native 都已嵌入程序集，
    rem 发布目录里的散落 DLL 不需要保留，只取 exe。
    if not exist "!OUT_DIR!" mkdir "!OUT_DIR!"
    move /y "!STAGE!\Wpfhw.exe" "!OUT_DIR!\Wpfhw.exe" >nul
    if errorlevel 1 (
        echo [ERROR] Cannot move Wpfhw.exe to "!OUT_DIR!".
        call :cleanup_failed "!STAGE!"
        call :cleanup_failed "!OUT_DIR!"
        exit /b 1
    )
    call :count_files "!OUT_DIR!"
    if not "!FILE_COUNT!"=="1" (
        echo [ERROR] !OUT_NAME! is not a single exe: found !FILE_COUNT! files in "!OUT_DIR!".
        call :cleanup_failed "!STAGE!"
        call :cleanup_failed "!OUT_DIR!"
        exit /b 1
    )
    rmdir /s /q "!STAGE!" >nul 2>nul
) else (
    rem 完整目录形态：把整个发布目录移到成品位置。
    move "!STAGE!" "!OUT_DIR!" >nul
    if errorlevel 1 (
        echo [ERROR] Cannot move publish output to "!OUT_DIR!".
        call :cleanup_failed "!STAGE!"
        call :cleanup_failed "!OUT_DIR!"
        exit /b 1
    )
)

exit /b 0

:count_files
set "FILE_COUNT=0"
for /f %%C in ('dir /b /a-d "%~1" 2^>nul ^| find /c /v ""') do set "FILE_COUNT=%%C"
exit /b 0

:cleanup_failed
set "FAILED_DIR=%~1"
if not exist "!FAILED_DIR!" exit /b 0
echo Cleaning failed output: !FAILED_DIR!
rmdir /s /q "!FAILED_DIR!" >nul 2>nul
if exist "!FAILED_DIR!" (
    echo [WARN] Could not fully remove "!FAILED_DIR!" - close any running Wpfhw.exe from it.
)
exit /b 0

:fail
echo.
echo Build failed.
pause
endlocal
exit /b 1
