#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'publish\BtUnlock.exe'
if (-not (Test-Path $exe)) {
    $exe = Join-Path $root 'src\BtUnlock.App\bin\Release\net10.0-windows10.0.22621.0\BtUnlock.exe'
}
if (-not (Test-Path $exe)) { throw '未找到 BtUnlock.exe，请先编译客户端或运行 scripts\build-app.cmd' }
Write-Host '正在安装 BtUnlock（自启动 + 凭据提供程序 + 锁屏提示）...' -ForegroundColor Cyan
& $exe --install
