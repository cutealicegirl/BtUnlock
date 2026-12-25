@echo off
chcp 65001 >nul
setlocal EnableDelayedExpansion
echo ============================================================
echo  BtUnlock 凭据提供程序 DLL 编译脚本
echo  要求：Visual Studio 2022 Build Tools + C++ 桌面开发 + Windows 11 SDK
echo ============================================================
echo.

set "VSDIR="
for %%V in ("C:\Program Files\Microsoft Visual Studio\2022\BuildTools" "C:\Program Files\Microsoft Visual Studio\2022\Community" "C:\Program Files\Microsoft Visual Studio\2022\Professional" "C:\Program Files\Microsoft Visual Studio\2022\Enterprise") do (
    if exist "%%~V\VC\Auxiliary\Build\vcvars64.bat" set "VSDIR=%%~V"
)
set "SRCDIR=%~dp0..\src\BtUnlock.CredentialProvider"
set "OUTDIR=%~dp0..\publish"
if not exist "%OUTDIR%" mkdir "%OUTDIR%"

if defined VSDIR (
    call "!VSDIR!\VC\Auxiliary\Build\vcvars64.bat" >nul
    if errorlevel 1 (
        echo [错误] 初始化 MSVC x64 环境失败
        pause
        exit /b 1
    )
    pushd "%SRCDIR%"
    cl /nologo /EHsc /std:c++17 /O2 /utf-8 /DUNICODE /D_UNICODE /LD ^
       BtUnlockCp.cpp BtUnlockCp.def ^
       /link /OUT:"%OUTDIR%\BtUnlockCp.dll" advapi32.lib shlwapi.lib ole32.lib user32.lib gdi32.lib crypt32.lib windowscodecs.lib
    set "RC=!ERRORLEVEL!"
    popd
) else (
    set "ZIG="
    if exist "%~dp0..\tools\zig\zig-windows-x86_64-0.13.0\zig.exe" set "ZIG=%~dp0..\tools\zig\zig-windows-x86_64-0.13.0\zig.exe"
    if not defined ZIG (
        where zig.exe >nul 2>&1 && set "ZIG=zig.exe"
    )
    if not defined ZIG (
        for /d %%Z in ("%TEMP%\zig\zig-windows-x86_64-*") do (
            if exist "%%~Z\zig.exe" set "ZIG=%%~Z\zig.exe"
        )
    )
    if not defined ZIG (
        echo [提示] 正在下载便携版 Zig/Clang 编译器（约 80MB，免安装）...
        if not exist "%TEMP%\zig" mkdir "%TEMP%\zig"
        powershell -NoProfile -Command "Invoke-WebRequest -Uri 'https://ziglang.org/download/0.13.0/zig-windows-x86_64-0.13.0.zip' -OutFile '%TEMP%\zig\zig.zip'; Expand-Archive -Path '%TEMP%\zig\zig.zip' -DestinationPath '%TEMP%\zig' -Force"
        for /d %%Z in ("%TEMP%\zig\zig-windows-x86_64-*") do (
            if exist "%%~Z\zig.exe" set "ZIG=%%~Z\zig.exe"
        )
    )
    if not defined ZIG (
        echo [错误] 无法获取 C++ 编译器。
        pause
        exit /b 1
    )
    echo [信息] 使用便携编译器：!ZIG!
    pushd "%SRCDIR%"
    "!ZIG!" c++ -target x86_64-windows-gnu -std=c++17 -O2 -shared -DUNICODE -D_UNICODE -DWIN32 -D_CRT_SECURE_NO_WARNINGS ^
       BtUnlockCp.cpp BtUnlockCp.def -o "%OUTDIR%\BtUnlockCp.dll" ^
       -lkernel32 -ladvapi32 -luser32 -lgdi32 -lole32 -loleaut32 -lcrypt32 -lshlwapi -lwindowscodecs
    set "RC=!ERRORLEVEL!"
    popd
)

if "!RC!" NEQ "0" (
    echo [错误] 编译失败，错误码 !RC!
    pause
    exit /b !RC!
)

echo.
echo [成功] 已生成 %OUTDIR%\BtUnlockCp.dll
echo 请将该 DLL 复制到 BtUnlock 客户端程序目录，或在客户端「安装与管理」中点一键安装。
pause
