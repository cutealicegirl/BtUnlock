@echo off
chcp 65001 >nul
setlocal
set "ROOT=%~dp0.."
set "STAGE=%ROOT%\dist\stage"

if exist "%STAGE%" rmdir /s /q "%STAGE%"

echo [1/5] 发布客户端（自包含 .NET 10 运行时，无需系统预装）...
dotnet publish "%ROOT%\src\BtUnlock.App\BtUnlock.App.csproj" -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o "%STAGE%" /nologo
if errorlevel 1 ( echo [错误] 客户端编译失败 & exit /b 1 )

echo [2/5] 发布后台监控（自包含 .NET 10 运行时）...
dotnet publish "%ROOT%\src\BtUnlock.BootAgent\BtUnlock.BootAgent.csproj" -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o "%STAGE%" /nologo
if errorlevel 1 ( echo [错误] 后台监控编译失败 & exit /b 1 )

echo [3/5] 清理运行时中应用不使用的调试组件...
for %%F in (mscordaccore.dll mscordbi.dll Microsoft.DiaSymReader.Native.amd64.dll) do (
    if exist "%STAGE%\%%F" del /q "%STAGE%\%%F"
)
for %%F in ("%STAGE%\mscordaccore_amd64_amd64_*.dll") do del /q "%%F"

echo [4/5] 复制凭据提供程序...
if exist "%ROOT%\publish\BtUnlockCp.dll" (
    copy /y "%ROOT%\publish\BtUnlockCp.dll" "%STAGE%\BtUnlockCp.dll" >nul
) else (
    echo [错误] 未找到 publish\BtUnlockCp.dll，请先运行 scripts\build-cp.cmd
    exit /b 1
)

echo [5/5] 打包安装包（NSIS）...
set "MAKENSIS="
where makensis.exe >nul 2>&1 && set "MAKENSIS=makensis.exe"
if not defined MAKENSIS if exist "%ROOT%\tools\nsis-3.11\makensis.exe" set "MAKENSIS=%ROOT%\tools\nsis-3.11\makensis.exe"
if not defined MAKENSIS (
    echo [错误] 未找到 makensis.exe，请安装 NSIS 3.x 或放到 tools\nsis-3.11\
    exit /b 1
)
"%MAKENSIS%" -INPUTCHARSET UTF8 "%ROOT%\installer\installer.nsi"
if errorlevel 1 ( echo [错误] 安装包打包失败 & exit /b 1 )
echo [完成] 安装包已输出到 dist\
