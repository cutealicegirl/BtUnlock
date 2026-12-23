# BtUnlock · 蓝牙锁（官方中文名）

> **免责声明 / Disclaimer**  
> **中文**：本软件**不可用于生产环境、公用电脑或安全要求高的环境**。蓝牙近接认证只凭「授权设备在附近」判断，无法识别持设备的人，不能替代密码、PIN 或双因素认证。仅限个人电脑使用，风险自负。  
> **English**: **NOT FOR PRODUCTION OR HIGH-SECURITY ENVIRONMENTS.** Bluetooth proximity cannot verify who holds the device and is no substitute for passwords, PINs or 2FA. Personal PCs only; use at your own risk.

应用名统一为 **BtUnlock**；「蓝牙锁」仅作为官方中文名在中文界面使用，英文 / 日文等其他语言界面不翻译品牌名。

手机**无需安装 App**：蓝牙靠近后，锁屏界面点「提交解锁」（鼠标左键 / Enter / 空格）进入桌面；设备离开约 5～10 秒自动锁屏。后台常驻，设置一次即可，无需一直开着窗口。

![icon](docs/icon-preview.png)

## 快速开始

1. Windows「设置 → 蓝牙和设备」配对手机 / 智能手表 / 手环。
2. 打开「蓝牙锁」→「授权设备」→ 点「授权此设备」（列表中显示具体类型与 MAC）。
3. 「解锁设置」填写 Windows 登录密码（**不是 Hello PIN**）并点「保存并验证密码」。
4. 按 `Win+L`，保持设备靠近，点「提交解锁」进入桌面。

Android 可在手机与 Windows 间连接一次「蓝牙网络共享 (PAN)」，识别更快更稳；iPhone 保持蓝牙开启即可。

## 主要功能

- **点击才进桌面**：锁屏左下角常驻「蓝牙锁」，不模拟按键，不自动无感登录；支持左键 / Enter / 空格提交。
- **离开自动锁屏**：后台 SYSTEM 服务持续检测，锁屏前二次复核以防误锁。
- **识别耗时**：「当前状态」显示本次与历史平均检测耗时（仅统计检测到授权设备在场，不含等待点击提交的时间）。
- **设置清单**：「当前状态」列出还差哪些设置才能实现完整锁屏与解锁，未完成项可一键跳转到对应页面。
- **界面可定制**：中 / 英 / 日三语切换、纯色或自定义图片背景、透明度调节、可选开机启动本窗口。
- **保持系统默认锁屏壁纸**，不替换 Windows 背景。

## 常见问题

| 问题 | 处理 |
| --- | --- |
| 锁屏没有「蓝牙锁」 | 「安装与卸载」→「修复解锁组件与服务」 |
| 点提交没反应 | 确认蓝牙开启、设备已授权、Windows 密码已保存、状态显示「设备在附近」 |
| 没有自动锁屏 | 确认「授权设备离开后自动锁屏」和「蓝牙检测」两个开关均为开启 |
| 换设备 / 卸载 | 「授权设备」取消旧设备授权；「彻底卸载蓝牙锁」清除服务、组件、密码、授权列表与程序文件 |

安装包会自动检测安装状态：未安装→直接全新安装（不显示安装方式提示）；已安装→修复安装（保留数据）、卸载后重装（清空数据）或仅卸载（进入独立卸载向导，确认 / 正在卸载 / 卸载完成均为卸载文案，不会继续显示安装页面）。修复安装固定覆盖到原目录，卸载后重装可另选目录。安装包文件名、安装向导各页面与程序界面均显示当前版本 v3.1.2，结束页附项目 GitHub 地址。

---

## English

**BtUnlock** lets a paired phone or wearable unlock Windows without any phone app. When a trusted device is nearby, the lock screen shows a persistent **BtUnlock** tile; left-click, press **Enter** or **Space** to submit unlock. When the device moves away or turns off Bluetooth, the PC auto-locks in ~5–10 seconds. A SYSTEM background service handles detection, so the settings window does not need to stay open.

**Quick start:** pair the device in Windows Bluetooth settings → authorize it in **Trusted Devices** → save your Windows sign-in password (not a Hello PIN) in **Unlock Setup** → press `Win+L` and submit unlock.

**Highlights:** click-to-unlock only (no injected input), auto-lock with pre-lock recheck, last & average detection time on the Status page (excluding the wait for your click), zh/en/ja languages, custom background color/image with opacity, optional startup launch, default Windows lock-screen wallpaper preserved.

**Disclaimer:** NOT FOR PRODUCTION OR HIGH-SECURITY ENVIRONMENTS. Proximity is a convenience signal, not identity verification. Personal PCs only.

---

## 开发说明 / Development

- 结构：`src/BtUnlock.App`（WPF 客户端与检测逻辑）、`src/BtUnlock.BootAgent`（SYSTEM 后台服务）、`src/BtUnlock.CredentialProvider`（C++ COM 凭据提供程序）、`installer`（NSIS 安装包）。
- 构建：`scripts\build-app.cmd` → `scripts\build-cp.cmd` → `scripts\build-installer.cmd`（.NET 8 SDK + C++ 桌面工具 + NSIS 3）。
- **3.0.0 更新**：首次安装不再显示安装方式提示页，检测到已安装时提供修复 / 卸载后重装 / 仅卸载三种操作与对应说明文字；安装包名、安装向导各页面、结束页与程序界面均显示版本号，结束页附上项目 GitHub 地址；「当前状态」新增完整功能设置清单，逐项列出还差哪些设置并支持一键跳转对应页面；整体界面换为浅色轻量现代化风格，统一按钮、导航、卡片与滑动开关的圆角与配色，托盘菜单同步换肤；语言选择框改为小巧紧凑下拉；修复选择「仅卸载」后仍走「选择安装位置 / 正在安装 / 安装完成」页面、卸载动作被塞进安装区块导致整套文案显示为安装的错误，改为移交给独立卸载器向导（确认 / 正在卸载 / 卸载完成）并在维护页后立即退出安装程序，卸载器新增卸载完成页与项目地址，卸载时不再要求 .NET 8 桌面运行时；同时修复已安装时仍显示「欢迎安装」欢迎页、修复安装可另选目录造成双份安装、卸载后重装忽略用户选定目录、维护流程标题与中止提示写死「安装」等同类状态与文案错配；修复从托盘唤起窗口时仍隐藏、任务栏按钮异常的问题，托盘图标按系统 DPI 选择合适尺寸，桌面与开始菜单快捷方式显式指定图标并刷新 Shell 图标缓存，避免白图标与模糊图标；修复后台监控服务因共享配置引用 WPF 类型导致的编译阻断（条件编译隔离，不增加服务内存占用）。
- **3.1.0 更新**：统一应用名规范，英文 / 日文及其他语言与安装包各页面一律显示 `BtUnlock`，「蓝牙锁」仅作为官方中文名在中文界面使用，不再用汉字取代原英文名；识别耗时改为「当前状态」最上方卡片的备注形式展示，不再单独占一个分区，检测中实时刷新当前耗时、解锁完成与确认在场即刻采样并即时更新界面；优化蓝牙在场确认与离开检测，锁屏态快速轮询、授权设备广播立即复检、锁屏组件读取间隔缩短至 400ms，配合滞回区与连续离开确认、锁屏前延迟二次复核和多源实时复核，避免误锁屏与难以解锁，实现更快速流畅安全精准的解锁与锁定体验；设备列表将已配对 / 已连接 / 已授权拆为三个固定槽位分开显示，不再在同一区域轮换文字，设备类型备注结合设备类别、名称、厂商与地址稳定推断，始终给出手机、电脑、手环、手表等最可能的具体类型；收窄托盘右键菜单弹框；使用说明与各处提示全部改为面向用户的表述，不再出现开发或技术用语；自定义背景图片时按图片明暗自动选择深色或浅色文字并配相反色柔光描边，叠加自适应对比度层（中间调图片自动加强），显著提升中文等文字在任意图片上的清晰度，动态生成的清单与设备列表文字也同步补光；加大母菜单（左侧主导航）主要选项的默认字号并优化与子级文字的字号层级比例；修复锁屏界面用键盘 Enter / 空格无法解锁的问题——此前「提交解锁」按钮未取得键盘焦点，按键被 LogonUI 交给磁贴列表而非提交动作，现提交按钮获得焦点且提交回调不再硬编码字段 ID，左键点击 / Enter / 空格三种方式均可正常解锁；精简界面中重复、非必要的灰色说明与页面副标题，移除开发向的技术性备注（如状态徽标、类型推断说明），识别耗时备注同步简化，只保留必要的状态与操作反馈；将语言、背景颜色、自定义图片与不透明度等非核心偏好集中到独立的「外观与语言」主菜单，侧栏只保留核心功能导航。
- **3.1.2 更新**：为随功能开启、关闭或状态变化而更新的注释与提示文字统一加上通用语义配色——绿色表示就绪 / 在场 / 已连接 / 已完成 / 密码已保存，青色表示已配对，紫色表示授权设备与授权状态，蓝色表示检测中 / 信息提示，琥珀色表示待完成 / 未就绪 / 设备离开，红色表示失败 / 未安装 / 验证未通过，灰色表示暂停 / 关闭 / 备注；同一分区内不同功能各自用独立颜色区分——当前状态卡片的标题、详情、授权设备数、就绪结论与识别耗时备注分层着色，待完成清单的勾选标记与正文分别按完成状态着色，安装区的就绪结论与安装检测结果分色且明细逐行按 ✔ / ✘ 着色，设备列表的配对 / 连接 / 授权三个徽标分别用青 / 绿 / 紫区分，最近记录按日志级别着色；所有动态状态色均绑定主题资源，切换自定义图片背景时按图片明暗自动调整，保持清晰可读；侧栏宣传语改为「手机靠近即解锁 / 手机端无需安装 App」主副两行，配左侧强调竖条与字号层级，中英日三语同步排版优化。
- **2.3 更新**：合并重复的安装入口，按安装状态自动提示安装 / 修复 / 卸载重装；「彻底卸载蓝牙锁」移除全部服务、组件、密码、授权数据、快捷方式与程序文件；安装包启动即检测安装状态并提供修复或卸载后重装；统一按钮配色与图形化开关；自定义图片背景时全部文字与按钮直接悬浮显示、去除分区框与底色；设备列表状态与授权备注固定槽位不再跳动。
- **2.2 更新**：修复点击「立即锁屏」导致界面卡死（改为独立进程异步锁屏）；开关改为清晰的滑动样式并统一按钮文案；现代化托盘右键菜单；降低前后台 CPU、句柄与后台服务内存占用；修复 SYSTEM 收紧权限导致普通权限客户端无法读写配置的问题。
- **2.1 更新**：锁屏提示改为「提交解锁」并支持左键 / Enter / 空格；修复已授权设备不显示在附近列表；新增识别耗时统计；中文名「蓝牙锁」、中英日三语与自定义背景；明确非生产环境免责声明。
- 日志：`C:\ProgramData\BtUnlock\btunlock.log`、`C:\Users\Public\btunlock-cp.log`（不含密码）。

## 许可证

[MIT](LICENSE)
