# BtUnlock · 手机蓝牙解锁电脑

Windows PC 端的蓝牙解锁工具：手机**无需安装任何 App**，只要手机蓝牙开着并靠近电脑，锁屏 / 登录界面即可自动解锁进入桌面；手机蓝牙关闭或远离后，锁屏停在密码界面，不会解锁。

> 解锁由系统级后台监控（计划任务 + SYSTEM 身份）与原生凭据提供程序完成，**不需要客户端程序常驻运行**。

![icon](docs/icon-preview.png)

## 功能特性

- **贴近即解锁，远离即保护**：后台监控持续检测已授权手机（BLE 被动广播 + 经典蓝牙链路双模），在场状态以 DPAPI 机器范围加密写入，凭据提供程序只接受有效期内的状态，防止重放。手机离开（蓝牙关闭 / 远离）并持续一段时间后，后台监控跨会话锁屏（SYSTEM 会话 0 通过 `WTSQueryUserToken` + `CreateProcessAsUser` 向交互会话投递 `LockWorkStation`），**即使桌面客户端未运行也会自动锁屏**。
- **开机登录界面也能自动解锁**：`BtUnlockAgent.exe` 由计划任务在开机时以 SYSTEM 身份启动，无需登录桌面、无需客户端运行。
- **锁屏选项常驻、点击解锁**：锁屏 / 登录界面左下角始终显示「BtUnlock 蓝牙解锁」磁贴（蓝牙关闭或手机不在场时也保留，只是状态提示不同）。手机靠近后状态变为「点『立即解锁』进入桌面」，点击磁贴内较大的「立即解锁」文字链接（或开启「全自动提交」由系统直接登录）即可进入桌面；不模拟任何鼠标/键盘操作。
- **原生凭据提供程序**（C++ / COM）：在锁屏磁贴上显示绿色挂锁 + 白色蓝牙符文图标（192px 的 32 位预乘 Alpha 位图，BITMAPV4HEADER + BI_BITFIELDS + Alpha 掩码，透明背景）、标题、实时状态文字与「立即解锁」命令链接。
- **锁屏提示条**：可在锁屏背景上叠加「蓝牙解锁已就绪」提示（可随卸载恢复原壁纸）。
- **可选的 WPF 设置界面**：授权设备管理（白名单 MAC）、配对/在场所需参数、锁屏提示、安装/卸载组件、日志查看；默认**不开机自启**。
- **一键安装包**：安装 / 卸载均覆盖客户端、凭据提供程序、COM 注册、后台监控计划任务、锁屏提示与数据清理。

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

## 卸载

「设置 → 应用 → 已安装的应用 → BtUnlock → 卸载」，或运行开始菜单中的「卸载 BtUnlock」。卸载会停止并删除后台监控任务、注销凭据提供程序、恢复锁屏壁纸、清理 `C:\ProgramData\BtUnlock` 数据与日志。

## 工作原理

```
手机蓝牙 ──BLE 广播 / 经典蓝牙链路──┐
                                    ▼
                    BtUnlockAgent.exe（计划任务，SYSTEM，常驻）
                                    │  每 ~2s 刷新
                                    ▼
             C:\ProgramData\BtUnlock\presence.bin（DPAPI 机器密钥加密）
                                    │  仅接受 ≤10s 的新鲜状态 + 白名单 MAC
                                    ▼
       LogonUI 中的 BtUnlockCp.dll（凭据提供程序，COM）
                                    │  自动提交凭据
                                    ▼
                               LSA 认证 → 进入桌面
```

- 白名单、开关、锁屏提示文案等配置位于 `C:\ProgramData\BtUnlock\config.json`（客户端界面写入）。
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
