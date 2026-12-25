@echo off
chcp 65001 >nul
setlocal
set "ROOT=%~dp0.."
dotnet publish "%ROOT%\src\BtUnlock.App\BtUnlock.App.csproj" -c Release -r win-x64 --self-contained false -o "%ROOT%\publish" /nologo
if errorlevel 1 (
    echo [错误] 客户端编译失败
    pause
    exit /b 1
)
echo [成功] 客户端已输出到 %ROOT%\publish
echo 提示：编译 BtUnlockCp.dll 后请运行 scripts\build-cp.cmd 并将其复制到 publish 目录。
pause
