# BtUnlock · 手机蓝牙解锁电脑

Windows PC 端的蓝牙解锁工具：手机**无需安装任何 App**，只要手机蓝牙开着并靠近电脑，锁屏 / 登录界面即可显示 BtUnlock 解锁选项，点一下进入桌面；手机蓝牙关闭或远离后，不会解锁，并在离开一段时间后**自动锁屏**。

> 解锁与离开自动锁屏都由系统级后台监控（计划任务 + SYSTEM 身份）与原生凭据提供程序完成，**不需要客户端程序常驻运行，客户端默认也不开机自启**。

![icon](docs/icon-preview.png)

## 功能特性

- **贴近即解锁，远离即保护**：后台监控持续检测已授权手机（BLE 被动广播 + 经典蓝牙链路双模），在场状态以 DPAPI 机器范围加密写入，凭据提供程序只接受有效期内的状态，防止重放。手机离开（蓝牙关闭 / 远离）并持续一段时间后，后台监控跨会话锁屏（SYSTEM 会话 0 通过 `WTSQueryUserToken` + `CreateProcessAsUser` 向交互会话投递 `LockWorkStation`），**即使桌面客户端未运行也会自动锁屏**。
- **开机登录界面也能自动解锁**：`BtUnlockAgent.exe` 由计划任务在开机时以 SYSTEM 身份启动，无需登录桌面、无需客户端运行。
- **锁屏选项常驻、点击解锁**：锁屏 / 登录界面左下角始终显示「BtUnlock 蓝牙解锁」磁贴（蓝牙关闭或手机不在场时也保留，只是状态提示不同）。手机靠近后状态变为「点『立即解锁』进入桌面」，点击磁贴内较大的「立即解锁」文字链接（或开启「全自动提交」由系统直接登录）即可进入桌面；不模拟任何鼠标/键盘操作。
- **原生凭据提供程序**（C++ / COM）：在锁屏磁贴上显示绿色挂锁 + 白色蓝牙符文图标（192px 的 32 位预乘 Alpha 位图，BITMAPV4HEADER + BI_BITFIELDS + Alpha 掩码，透明背景）、标题、实时状态文字与「立即解锁」命令链接。
- **保持系统默认锁屏壁纸**：不替换、不叠加 Windows 锁屏背景；解锁选项以原生凭据提供程序磁贴常驻在左下角。旧版若把锁屏背景替换成提示图，可在客户端「锁屏壁纸」页一键恢复系统默认壁纸。
- **可选的 WPF 设置界面**：授权设备管理（白名单 MAC）、配对/在场所需参数、锁屏壁纸恢复、安装/卸载组件、日志查看；默认**不开机自启**。
- **一键安装包**：安装 / 卸载均覆盖客户端、凭据提供程序、COM 注册、后台监控计划任务与数据清理，不修改系统锁屏壁纸。

## 运行要求

- Windows 10 / 11 x64
- 已配对过手机的电脑蓝牙适配器
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)（仅客户端 UI 需要；后台监控与解锁组件为原生/框架依赖运行时）

## 安装

1. 从 [Releases](../../releases) 下载最新的 `BtUnlock-Setup-x.y.z.exe`。
2. 右键「以管理员身份运行」（或在弹出的 UAC 中确认）。
3. 安装程序会：
   - 复制客户端、后台监控与凭据提供程序到 `C:\Program Files\BtUnlock`；
   - 注册 COM 凭据提供程序；
   - 注册开机计划任务 `BtUnlockBootMonitor`（SYSTEM、开机触发、无运行时长限制）并立即启动；
   - 创建开始菜单 / 桌面快捷方式，并在「应用和功能」中登记卸载项。
4. 首次使用：打开客户端 → 手机蓝牙与电脑配对 → 在客户端中授权该手机（写入白名单）→ 按 `Win+L` 锁屏验证。

## 使用说明

### 首次配置

1. Windows「设置 → 蓝牙和设备 → 添加设备」配对手机。
2. Android 手机开启「蓝牙网络共享」（设置 → 连接 → 网络共享 → 蓝牙网络共享），在 Windows 手机设备详情中「个人局域网 (PAN) → 加入 → 接入点 → 连接」一次；之后由看门狗维持自动重连。iPhone 不支持蓝牙网络共享，可用 BLE/RSSI 兜底模式。
3. 打开 BtUnlock 客户端 →「授权设备」授权该手机（写入白名单）→「解锁与安全」填写 Windows 密码并保存、安装凭据提供程序 →「一键安装」。
4. 安装完成即可关闭客户端；后台监控 `BtUnlockBootMonitor` 会随开机自动运行，配置修改会被后台代理自动热重载。

### 日常使用

| 场景 | 行为 |
| --- | --- |
| 开机登录界面 / `Win+L` 锁屏 | 左下角**始终显示**「🔒 BtUnlock 蓝牙解锁」磁贴（蓝牙关闭或手机不在场也保留，只是状态文字不同） |
| 授权手机靠近 | 状态变为「授权手机已靠近 · 点『立即解锁』进入桌面」，点「立即解锁」或按回车进入桌面；不模拟任何点击。若勾选「全自动提交」，则无需点击直接进入桌面 |
| 手机离开 / 关闭蓝牙 | 连续确认 3 次且超过 4 秒宽限后自动锁屏（信号直接丢失最晚约 12 秒），冷却 10 秒防抖；**即使客户端未运行也会锁屏** |
| 暂停 / 关闭自动锁屏 | 客户端主页「快速开关」→「暂停监控」或「手机离开时自动锁屏」，后台代理实时生效 |

**客户端与后台的关系**：`BtUnlock.exe` 只是可选的设置界面（默认不开机自启）；解锁判定与离开锁屏均由 SYSTEM 身份的 `BtUnlockAgent.exe` 完成。后台代理运行在会话 0，检测到手机离开时通过 `WTSQueryUserToken` + `DuplicateTokenEx` + `CreateProcessAsUser` 向用户所在的交互会话投递 `LockWorkStation`，并在触发前检查目标会话是否已处于锁屏界面（LogonUI.exe）以避免重复锁屏。

**常用配置项**（`C:\ProgramData\BtUnlock\config.json`，建议通过客户端界面修改）：

| 字段 | 默认值 | 说明 |
| --- | --- | --- |
| `AutoLock` | `true` | 手机离开时自动锁屏 |
| `AutoLockCooldownSec` | `10` | 两次自动锁屏的最小间隔（秒） |
| `LockGraceSec` | `4` | 离开后的宽限时间（秒） |
| `AbsentConfirmCount` | `3` | 判定离开所需的连续确认次数 |
| `SignalLossTimeoutSec` | `12` | 信号直接丢失时的最长锁屏等待（秒） |
| `AutoSubmitCredential` | `false` | 关闭=锁屏显示磁贴需点击「立即解锁」；开启=全自动提交 |
| `AutoUnlock` / `Enabled` | `true` | 解锁能力与蓝牙监控总开关 |

### 常见问题

- **锁屏选项消失？** 新版本左下角磁贴常驻；若整个 BtUnlock 选项都不见，检查客户端「一键安装」/凭据提供程序 COM 注册状态。
- **没有自动锁屏？** 确认已勾选「手机离开时自动锁屏」、授权设备白名单非空、未暂停监控；查看 `C:\Users\Public\btunlock-boot.log` 中的「授权设备已离开」「触发自动锁屏」「已向会话」日志。
- **重启后首次登录要手动输密码？** BitLocker 预启动阶段或 LogonUI 尚未加载蓝牙栈时无法检测手机，属系统限制；进入桌面后即恢复。

## 卸载

「设置 → 应用 → 已安装的应用 → BtUnlock → 卸载」，或运行开始菜单中的「卸载 BtUnlock」。卸载会停止并删除后台监控任务、注销凭据提供程序、恢复锁屏壁纸、清理 `C:\ProgramData\BtUnlock` 数据与日志。

## 工作原理

```
手机蓝牙 ──BLE 广播 / 经典蓝牙链路──┐
                                    ▼
                    BtUnlockAgent.exe（计划任务，SYSTEM，常驻）
                       │                              │
   每 ~2s 刷新在场状态  │                              │ 手机离开（宽限 + 连续确认）
                       ▼                              ▼
   C:\ProgramData\BtUnlock\presence.bin        跨会话投递 LockWorkStation
   （DPAPI 机器密钥加密）                       （WTSQueryUserToken + CreateProcessAsUser
                       │                        → 交互会话 LogonUI）
   仅接受 ≤10s 的新鲜状态 + 白名单 MAC                  │
                       ▼                              ▼
       LogonUI 中的 BtUnlockCp.dll（凭据提供程序，COM）  自动锁屏
                       │  显示磁贴，点击「立即解锁」提交凭据
                       ▼
                  LSA 认证 → 进入桌面
```

- 白名单、开关等配置位于 `C:\ProgramData\BtUnlock\config.json`（客户端界面写入）。
- 诊断日志：`C:\ProgramData\BtUnlock\btunlock.log`（客户端）、`C:\Users\Public\btunlock-boot.log`（后台监控）、`C:\Users\Public\btunlock-cp.log`（凭据提供程序，不含密码）。

## 目录结构

```
src/
  BtUnlock.App/                  WPF 设置界面（.NET 8）
  BtUnlock.BootAgent/            登录前/后台常驻监控（.NET 8 控制台）
  BtUnlock.CredentialProvider/   原生凭据提供程序（C++17，COM DLL）
installer/
  installer.nsi                  NSIS 安装包脚本
  BtUnlockBootMonitor.xml        开机后台监控计划任务定义（UTF-16）
scripts/
  make_icons.py                  图标生成（Pillow + numpy）
  build-app.cmd / build-cp.cmd   构建脚本
  build-installer.cmd            一键打包安装包
docs/
  icon-preview.png
```

## 从源码构建

```powershell
# 1. 客户端与后台监控（需要 .NET 8 SDK）
dotnet publish src\BtUnlock.App\BtUnlock.App.csproj -c Release -r win-x64 --self-contained false -o dist\stage
dotnet publish src\BtUnlock.BootAgent\BtUnlock.BootAgent.csproj -c Release -r win-x64 --self-contained false -o dist\stage

# 2. 凭据提供程序（MSVC 或 Zig/Clang，见 scripts\build-cp.cmd）
scripts\build-cp.cmd
copy publish\BtUnlockCp.dll dist\stage\

# 3. 安装包（需要 NSIS 3.x）
makensis installer\installer.nsi
```

或直接运行 `scripts\build-installer.cmd`。

## 安全说明

- `presence.bin` 使用 DPAPI `CRYPTPROTECT_LOCAL_MACHINE` 加密，并校验时间戳新鲜度与白名单 MAC，过期或未授权一律拒绝。
- 解密后的登录凭据仅保存在 `C:\ProgramData\BtUnlock\cred.bin`（同样 DPAPI 机器范围加密），仅 SYSTEM / Administrators / 当前用户可读；卸载时删除。
- 该工具默认信任本机管理员；请勿在多人共用且互不信任的电脑上使用。

## 许可证

[MIT](LICENSE)
