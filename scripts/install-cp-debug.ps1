#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$stage = Join-Path $root 'dist\stage'
$dstDir = Join-Path $env:ProgramFiles 'BtUnlock'
if (-not (Test-Path $dstDir)) { New-Item -ItemType Directory -Path $dstDir | Out-Null }

# 1) 凭据提供程序 DLL
$src = Join-Path $root 'publish\BtUnlockCp.dll'
$dst = Join-Path $dstDir 'BtUnlockCp.dll'
if (-not (Test-Path $src)) { throw "missing publish BtUnlockCp.dll" }
Copy-Item -LiteralPath $src -Destination $dst -Force
$h1 = (Get-FileHash -LiteralPath $src -Algorithm SHA256).Hash
$h2 = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
Write-Host "installed $dst"
Write-Host "cp sha256 $h2"
if ($h1 -ne $h2) { throw "cp hash mismatch after copy" }

# 2) 后台代理（含离开自动锁屏跨会话支持）：停任务/进程 -> 替换 -> 重新启动
$taskName = 'BtUnlockBootMonitor'
$task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
if ($task) { Stop-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue }
Get-Process -Name 'BtUnlockAgent' -ErrorAction SilentlyContinue | ForEach-Object {
    try { Stop-Process -Id $_.Id -Force -ErrorAction SilentlyContinue } catch { }
}
Start-Sleep -Milliseconds 900

foreach ($f in @('BtUnlockAgent.exe', 'BtUnlockAgent.dll', 'BtUnlockAgent.deps.json', 'BtUnlockAgent.runtimeconfig.json')) {
    $s = Join-Path $stage $f
    if (Test-Path -LiteralPath $s) {
        Copy-Item -LiteralPath $s -Destination (Join-Path $dstDir $f) -Force
    }
}
$agentSrc = Join-Path $stage 'BtUnlockAgent.dll'
$agentDst = Join-Path $dstDir 'BtUnlockAgent.dll'
if ((Get-FileHash -LiteralPath $agentSrc -Algorithm SHA256).Hash -ne (Get-FileHash -LiteralPath $agentDst -Algorithm SHA256).Hash) {
    throw "agent hash mismatch after copy"
}
Write-Host "agent updated: $agentDst"

if (-not $task) {
    $xml = Join-Path $root 'installer\BtUnlockBootMonitor.xml'
    if (Test-Path -LiteralPath $xml) {
        & schtasks.exe /Create /TN $taskName /XML $xml /F | Out-Null
    }
}
try { Start-ScheduledTask -TaskName $taskName -ErrorAction Stop } catch {
    & schtasks.exe /Run /TN $taskName | Out-Null
}
Start-Sleep -Seconds 2
$running = Get-Process -Name 'BtUnlockAgent' -ErrorAction SilentlyContinue
if ($running) { Write-Host "agent started: pid=$($running[0].Id) session=$($running[0].SessionId)" }
else { Write-Warning "agent is not running yet; check task $taskName" }

# 3) 桌面客户端（正在运行时文件被占用则跳过；退出 BtUnlock 窗口后重跑即可生效）
try {
    foreach ($f in @('BtUnlock.dll', 'BtUnlock.exe')) {
        Copy-Item -LiteralPath (Join-Path $stage $f) -Destination (Join-Path $dstDir $f) -Force -ErrorAction Stop
    }
    Write-Host "client updated (restart BtUnlock to take effect)"
} catch {
    Write-Host "client skipped (BtUnlock is running; close it and rerun to update)"
}

# 4) 恢复 Windows 系统默认锁屏壁纸（旧版提示背景）
$restoreExe = Join-Path $stage 'BtUnlock.exe'
if (Test-Path -LiteralPath $restoreExe) {
    & $restoreExe --restore-lock-screen --silent 2>$null
    Write-Host "system default lock screen wallpaper restored"
}

$log = 'C:\ProgramData\BtUnlock\btunlock-cp.log'
if (Test-Path $log) { Remove-Item -LiteralPath $log -Force }
Write-Host "cp log cleared"
Write-Host "DONE"
