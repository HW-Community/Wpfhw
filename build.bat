@echo off
chcp 65001 >nul
rem ============================================================
rem Wpfhw build script（纯 .NET）
rem
rem Usage:
rem   build.bat [Release|Debug] [all|self|fx-single|fx-full]
rem
rem   all       = build all three publish flavors (default)
rem   self      = self-contained folder (no .NET needed, no self-extract)
rem   fx-single = framework-dependent single-file exe
rem   fx-full   = framework-dependent full directory
rem
rem The only requirement:
rem   - .NET 10 SDK (x64)
rem
rem 托盘与 CLI 都在 Wpfhw 主进程内实现，构建只需要 .NET SDK。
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

for %%M in (!MODES!) do (
    call :publish_one %%M
    if errorlevel 1 goto :fail
)

echo.
echo =====================================
echo Build complete
echo =====================================
echo Publish root: !DIST!
if exist "!DIST!\self-contained\Wpfhw.exe" echo   self-contained:        !DIST!\self-contained\
if exist "!DIST!\framework-single\Wpfhw.exe" echo   framework single:      !DIST!\framework-single\Wpfhw.exe
if exist "!DIST!\framework-full\Wpfhw.exe" echo   framework full:        !DIST!\framework-full\
echo.
echo Notes:
echo   - Every artifact is smoke-tested with: Wpfhw.exe --selftest  (exit code 0 = pass).
echo   - Tray and CLI are compiled into Wpfhw.exe; no extra component is extracted at runtime.
echo   - self-contained and framework-full are folders: run Wpfhw.exe inside them.
echo   - framework-* outputs require .NET 10 Desktop Runtime x64 on the target:
echo     https://dotnet.microsoft.com/download/dotnet/10.0/runtime
echo     Direct link: https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe
echo.
echo If the app shows no window after "Windows protected your PC" - "Run anyway",
echo diagnose from the publish folder (this prints a report with the failing check):
echo     cd dist\!CONFIG!\framework-full
echo     Wpfhw.exe --selftest
echo     type selftest.log
echo     type "%LOCALAPPDATA%\Wpfhw\app.log"
echo If you need a self-contained single-file exe, publish it manually with:
echo     dotnet publish wpfhw\wpfhw.csproj -c !CONFIG! -r win-x64 --self-contained true
echo       -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist\!CONFIG!\self-contained-single
echo Note: single-file self-extraction needs a writable TEMP; folder builds do not.
endlocal
exit /b 0

:publish_one
set "FLAVOR=%~1"
set "OUT_NAME="
set "SELF=false"
set "SINGLE=false"
if /I "!FLAVOR!"=="self" (
    set "OUT_NAME=self-contained"
    set "SELF=true"
    set "SINGLE=false"
)
if /I "!FLAVOR!"=="fx-single" (
    set "OUT_NAME=framework-single"
    set "SELF=false"
    set "SINGLE=true"
)
if /I "!FLAVOR!"=="fx-full" (
    set "OUT_NAME=framework-full"
    set "SELF=false"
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

echo.
echo --- Publishing !OUT_NAME! ---
dotnet publish "!ROOT!\wpfhw\wpfhw.csproj" -c !CONFIG! -r win-x64 --self-contained !SELF! -p:PublishSingleFile=!SINGLE! -p:IncludeNativeLibrariesForSelfExtract=false -p:DebugType=embedded -o "!OUT_DIR!" -v:minimal -nologo
if errorlevel 1 (
    call :cleanup_failed "!OUT_DIR!"
    exit /b 1
)

if not exist "!OUT_DIR!\Wpfhw.exe" (
    echo [ERROR] !OUT_DIR!\Wpfhw.exe was not generated.
    call :cleanup_failed "!OUT_DIR!"
    exit /b 1
)

call :smoke_one "!OUT_DIR!" "!OUT_NAME!"
if errorlevel 1 (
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
endlocal
exit /b 1

rem ---------- Artifact self-test ----------
rem Runs the published exe with --selftest: it enters the real managed startup
rem path without creating a window and checks everything needed before the main
rem window can appear (writable program folder, writable TEMP for the single-file
rem bundle, log file, data folder).
rem Exit code 0 = pass, 3 = a check failed, anything else = the process died
rem before managed startup (the silent-death fingerprint after SmartScreen).
:smoke_one
set "SMOKE_DIR=%~1"
set "SMOKE_NAME=%~2"
echo.
echo --- Self-test !SMOKE_NAME! ---
if not exist "!SMOKE_DIR!\Wpfhw.exe" (
    echo [ERROR] !SMOKE_DIR!\Wpfhw.exe missing before self-test.
    exit /b 1
)

set "SMOKE_HOME_EXISTED=0"
if exist "!SMOKE_DIR!\.wpfhw" set "SMOKE_HOME_EXISTED=1"
set "SMOKE_MC_EXISTED=0"
if exist "!SMOKE_DIR!\.minecraft" set "SMOKE_MC_EXISTED=1"

set "WPFHW_SMOKE_EXE=!SMOKE_DIR!\Wpfhw.exe"
set "WPFHW_SMOKE_TIMEOUT_MS=180000"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; $psi = New-Object System.Diagnostics.ProcessStartInfo; $psi.FileName = $env:WPFHW_SMOKE_EXE; $psi.Arguments = '--selftest'; $psi.UseShellExecute = $false; $p = [System.Diagnostics.Process]::Start($psi); if ($null -eq $p) { exit 127 }; if (-not $p.WaitForExit([int]$env:WPFHW_SMOKE_TIMEOUT_MS)) { try { $p.Kill() } catch {}; exit 124 }; exit $p.ExitCode"
set "SMOKE_CODE=!ERRORLEVEL!"

if not "!SMOKE_CODE!"=="0" (
    echo [ERROR] Self-test failed for !SMOKE_NAME! exit code !SMOKE_CODE!.
    if exist "!SMOKE_DIR!\selftest.log" (
        echo --- selftest.log ---
        type "!SMOKE_DIR!\selftest.log"
        echo ---------------------
    ) else (
        echo   selftest.log was not written at all.
        echo   The exe died before managed startup - typically a single-file
        echo   bundle extraction failure: TEMP not writable, policy, or AV.
        echo   Try: set DOTNET_BUNDLE_EXTRACT_BASE_DIR=!LOCALAPPDATA!\Wpfhw\bundle
    )
    exit /b 1
)

echo Self-test PASS: !SMOKE_NAME!
set "WPFHW_SMOKE_EXE=!SMOKE_DIR!\Wpfhw.exe"
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ErrorActionPreference='Stop'; $psi = New-Object System.Diagnostics.ProcessStartInfo; $psi.FileName = $env:WPFHW_SMOKE_EXE; $psi.Arguments = '--version'; $psi.UseShellExecute = $false; $psi.RedirectStandardOutput = $true; $p = [System.Diagnostics.Process]::Start($psi); if ($null -eq $p) { exit 127 }; $out = $p.StandardOutput.ReadToEnd(); if (-not $p.WaitForExit(30000)) { try { $p.Kill() } catch {}; exit 124 }; if ($p.ExitCode -ne 0 -or $out -notmatch 'Wpfhw 1\.0\.0') { exit 1 }"
if errorlevel 1 (
    echo [ERROR] CLI check failed for !SMOKE_NAME!.
    exit /b 1
)
echo CLI check PASS: !SMOKE_NAME!
if exist "!SMOKE_DIR!\selftest.log" del /q "!SMOKE_DIR!\selftest.log" >nul 2>nul
if "!SMOKE_HOME_EXISTED!"=="0" if exist "!SMOKE_DIR!\.wpfhw" rmdir /s /q "!SMOKE_DIR!\.wpfhw" >nul 2>nul
if "!SMOKE_MC_EXISTED!"=="0" if exist "!SMOKE_DIR!\.minecraft" rmdir /s /q "!SMOKE_DIR!\.minecraft" >nul 2>nul
exit /b 0
