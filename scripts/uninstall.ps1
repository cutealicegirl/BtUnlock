#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'publish\BtUnlock.exe'
if (-not (Test-Path $exe)) {
    $exe = Join-Path $root 'src\BtUnlock.App\bin\Release\net10.0-windows10.0.22621.0\BtUnlock.exe'
}
if (-not (Test-Path $exe)) { throw '未找到 BtUnlock.exe' }
Write-Host '正在卸载 BtUnlock...' -ForegroundColor Yellow
& $exe --uninstall
