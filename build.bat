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
rem 构建只需要 .NET SDK。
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

rem 旧版产出过 framework-full，现在只需要三种形态，清掉避免混淆。
if exist "!DIST!\framework-full" rmdir /s /q "!DIST!\framework-full" >nul 2>nul

for %%M in (!MODES!) do (
    call :publish_one %%M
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
echo     libraries to a writable temp folder on first launch.
echo   - framework-single is one exe and needs .NET 10 Desktop Runtime x64.
echo   - framework-single embeds WebView2Loader.dll and releases it on first login.
echo   - .NET runtime download:
echo     https://dotnet.microsoft.com/download/dotnet/10.0/runtime
pause
endlocal
exit /b 0

:publish_one
set "FLAVOR=%~1"
set "OUT_NAME="
set "SELF=false"
set "SINGLE=false"
set "NATIVE=false"
set "EMBED_WPF=false"
set "DELETE_LOADER=false"
set "DELETE_NATIVE=false"
if /I "!FLAVOR!"=="self-full" (
    set "OUT_NAME=self-contained"
    set "SELF=true"
    set "SINGLE=false"
    set "NATIVE=false"
)
if /I "!FLAVOR!"=="self-single" (
    set "OUT_NAME=self-contained-single"
    set "SELF=true"
    set "SINGLE=true"
    set "NATIVE=false"
    set "EMBED_WPF=true"
    set "DELETE_NATIVE=true"
)
if /I "!FLAVOR!"=="fx-single" (
    set "OUT_NAME=framework-single"
    set "SELF=false"
    set "SINGLE=true"
    set "NATIVE=false"
    set "DELETE_LOADER=true"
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
dotnet publish "!ROOT!\wpfhw\wpfhw.csproj" -c !CONFIG! -r win-x64 --self-contained !SELF! -p:PublishSingleFile=!SINGLE! -p:IncludeNativeLibrariesForSelfExtract=!NATIVE! -p:EmbedWpfNative=!EMBED_WPF! -p:DebugType=embedded -o "!OUT_DIR!" -v:minimal -nologo
if errorlevel 1 (
    call :cleanup_failed "!OUT_DIR!"
    exit /b 1
)

if not exist "!OUT_DIR!\Wpfhw.exe" (
    echo [ERROR] !OUT_DIR!\Wpfhw.exe was not generated.
    call :cleanup_failed "!OUT_DIR!"
    exit /b 1
)

rem 单 exe 产物：WebView2Loader.dll 已嵌入程序集，首次登录时释放，不需要留在目录里。
if /I "!DELETE_LOADER!"=="true" if exist "!OUT_DIR!\WebView2Loader.dll" (
    del /q "!OUT_DIR!\WebView2Loader.dll" >nul 2>nul
)

rem 自包含单 exe：WPF native 已嵌入程序集，启动时释放到可写目录，不再依赖 TEMP。
if /I "!DELETE_NATIVE!"=="true" (
    for %%F in (D3DCompiler_47_cor3.dll PenImc_cor3.dll PresentationNative_cor3.dll vcruntime140_cor3.dll wpfgfx_cor3.dll) do (
        if exist "!OUT_DIR!\%%F" del /q "!OUT_DIR!\%%F" >nul 2>nul
    )
    if exist "!OUT_DIR!\WebView2Loader.dll" del /q "!OUT_DIR!\WebView2Loader.dll" >nul 2>nul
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


