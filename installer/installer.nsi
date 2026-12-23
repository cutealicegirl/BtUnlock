Unicode true

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "nsDialogs.nsh"

!define APPNAME "BtUnlock"
!define APPVER "3.1.2"
!define PUBLISHER "BtUnlock"
!define STAGE "..\dist\stage"
!define CLSID "{7E6F3A41-9C2B-4D8E-B1A5-2F0C8D4E7A19}"
!define PROJECT_URL "https://github.com/cutealicegirl/BtUnlock"

Name "BtUnlock ${APPVER}"
; 安装程序窗口兼用于维护（修复 / 重装 / 卸载），标题不写死「安装」以免卸载流程出现安装文案
Caption "BtUnlock ${APPVER} 安装 / 维护"
OutFile "..\dist\BtUnlock-Setup-${APPVER}.exe"
InstallDir "$PROGRAMFILES64\BtUnlock"
InstallDirRegKey HKLM "Software\BtUnlock" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma

VIProductVersion "3.1.2.0"
VIAddVersionKey /LANG=2052 "ProductName" "BtUnlock"
VIAddVersionKey /LANG=2052 "FileDescription" "BtUnlock 安装程序"
VIAddVersionKey /LANG=2052 "CompanyName" "${PUBLISHER}"
VIAddVersionKey /LANG=2052 "FileVersion" "${APPVER}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${APPVER}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "MIT License"

!define MUI_ICON "..\src\BtUnlock.App\Assets\app.ico"
!define MUI_UNICON "..\src\BtUnlock.App\Assets\app.ico"
!define MUI_ABORTWARNING
!define MUI_UNABORTWARNING
!define MUI_ABORTWARNING_TEXT "确定要退出 BtUnlock v${APPVER} 安装 / 维护向导吗？"
!define MUI_UNABORTWARNING_TEXT "确定要退出 BtUnlock v${APPVER} 卸载程序吗？"
!define MUI_FINISHPAGE_RUN "$INSTDIR\BtUnlock.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开 BtUnlock"
!define MUI_WELCOMEPAGE_TITLE "欢迎安装 BtUnlock v${APPVER}"
!define MUI_WELCOMEPAGE_TEXT "BtUnlock v${APPVER} 通过已授权蓝牙设备的靠近与离开，实现锁屏提交解锁与自动锁屏。$\r$\n$\r$\n免责声明：本软件不可用于生产环境、公用电脑或安全要求高的环境；蓝牙近接认证无法验证持设备者身份，仅限个人电脑使用，风险自负。"
; 结束页直接列出版本号与项目地址，并保留可点击链接
!define MUI_FINISHPAGE_TITLE "BtUnlock v${APPVER} 安装完成"
!define MUI_FINISHPAGE_TEXT "BtUnlock v${APPVER} 已安装完成，后台服务已启动。$\r$\n打开 BtUnlock 即可查看还差哪些设置就能使用完整的锁屏与解锁功能。$\r$\n$\r$\n开源项目地址：${PROJECT_URL}$\r$\n$\r$\n设置一次即可，之后无需保持本窗口运行。"
!define MUI_FINISHPAGE_LINK "在浏览器中打开 GitHub 项目主页"
!define MUI_FINISHPAGE_LINK_LOCATION "${PROJECT_URL}"

Var /GLOBAL IsInstalled
Var /GLOBAL InstalledVersion
Var /GLOBAL DetectedInstallDir
Var /GLOBAL InstallMode
Var /GLOBAL ModeDialog
Var /GLOBAL ModeStatus
Var /GLOBAL ModeHint
Var /GLOBAL HintRepair
Var /GLOBAL HintClean
Var /GLOBAL HintUninstall
Var /GLOBAL RadioRepair
Var /GLOBAL RadioClean
Var /GLOBAL RadioUninstall

; 首次安装：欢迎页 → 安装；已安装：维护方式页 → 按选择进入安装或卸载，绝不混用安装文案
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreWelcome
!insertmacro MUI_PAGE_WELCOME
Page custom PageInstallMode PageInstallModeLeave
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreDirectory
!insertmacro MUI_PAGE_DIRECTORY
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreInstFiles
!insertmacro MUI_PAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreFinish
!insertmacro MUI_PAGE_FINISH

; 独立卸载器：确认 → 正在卸载 → 卸载完成（全部使用卸载文案）
!define MUI_UNCONFIRMPAGE_TEXT_TOP "即将彻底卸载 BtUnlock v${APPVER}，清除全部数据与程序文件。$\r$\n点击 [卸载(U)] 开始卸载。"
!define MUI_UNCONFIRMPAGE_TEXT_LOCATION "卸载目录: "
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!define MUI_FINISHPAGE_TITLE "BtUnlock v${APPVER} 已卸载"
!define MUI_FINISHPAGE_TEXT "BtUnlock v${APPVER} 已彻底卸载：后台服务、锁屏解锁组件、已保存密码、授权设备、设置、快捷方式与程序文件均已清除。$\r$\n$\r$\n开源项目地址：${PROJECT_URL}$\r$\n$\r$\n点击 [完成(F)] 关闭卸载程序。"
!define MUI_FINISHPAGE_LINK "在浏览器中打开 GitHub 项目主页"
!define MUI_FINISHPAGE_LINK_LOCATION "${PROJECT_URL}"
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "SimpChinese"

Function FileWriteSetupLog
    Exch $R0
    Push $R1
    ClearErrors
    FileOpen $R1 "setup-log.txt" a
    IfErrors done
    FileSeek $R1 0 END
    FileWrite $R1 "[setup] $R0$\r$\n"
    FileClose $R1
done:
    Pop $R1
    Pop $R0
FunctionEnd

Function .onInit
    SetRegView 64
    SetShellVarContext all

    ; 检测当前安装状态，决定全新安装 / 修复安装 / 卸载后重装 / 仅卸载
    StrCpy $IsInstalled "0"
    StrCpy $InstalledVersion ""
    StrCpy $InstallMode "0"
    ReadRegStr $InstalledVersion HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "DisplayVersion"
    ReadRegStr $DetectedInstallDir HKLM "Software\BtUnlock" "InstallDir"
    StrCmp $DetectedInstallDir "" det_dir_empty
    Goto det_dir_done
det_dir_empty:
    StrCpy $DetectedInstallDir "$PROGRAMFILES64\BtUnlock"
det_dir_done:
    IfFileExists "$DetectedInstallDir\BtUnlock.exe" 0 not_installed
        StrCpy $IsInstalled "1"
        StrCmp $InstalledVersion "" 0 not_installed
            StrCpy $InstalledVersion "旧版"
not_installed:
FunctionEnd

; .NET 8 桌面运行时只在真正要安装时检查，卸载不应被运行时缺失挡住
Function CheckDotNet
    FindFirst $0 $1 "$PROGRAMFILES64\dotnet\shared\Microsoft.WindowsDesktop.App\8.*"
    FindClose $0
    StrCmp $1 "" 0 dotnet_ok
        MessageBox MB_OK|MB_ICONSTOP ".NET 8 桌面运行时未安装。$\r$\n请先安装 .NET 8 Desktop Runtime (x64) 后再运行本安装程序。$\r$\nhttps://dotnet.microsoft.com/download/dotnet/8.0"
        Quit
dotnet_ok:
FunctionEnd

Function PreWelcome
    ${If} $IsInstalled == "1"
        Abort
    ${EndIf}
FunctionEnd

Function PreDirectory
    ; 仅卸载模式不出现任何安装页面（正常流程已在维护页退出，此处兜底）
    ${If} $InstallMode == "2"
        Abort
    ${EndIf}
    ; 修复安装固定覆盖到已安装目录，不允许另选目录造成双份安装
    ${If} $IsInstalled == "1"
    ${AndIf} $InstallMode == "0"
        Abort
    ${EndIf}
FunctionEnd

Function PreInstFiles
    ${If} $InstallMode == "2"
        Abort
    ${EndIf}
    Call CheckDotNet
FunctionEnd

Function PreFinish
    ${If} $InstallMode == "2"
        Abort
    ${EndIf}
FunctionEnd

Function PageInstallMode
    ; 首次安装直接跳过安装方式选择页，不显示任何「首次安装」提示文字
    ${If} $IsInstalled != "1"
        Abort
    ${EndIf}

    nsDialogs::Create 1018
    Pop $ModeDialog
    ${If} $ModeDialog == error
        Abort
    ${EndIf}

    ${If} $InstalledVersion == "旧版"
        StrCpy $0 "旧版"
    ${Else}
        StrCpy $0 "v$InstalledVersion"
    ${EndIf}
    ${NSD_CreateLabel} 0 0 100% 26u "检测到已安装 BtUnlock $0（$DetectedInstallDir）。$\r$\n本次安装包版本 v${APPVER}，请选择本次操作方式："
    Pop $ModeStatus

    ${NSD_CreateRadioButton} 6u 30u 100% 11u "修复安装（推荐）—— 保留授权设备、Windows 密码与全部设置"
    Pop $RadioRepair
    ${NSD_Check} $RadioRepair
    ${NSD_CreateLabel} 18u 42u 100% 11u "覆盖升级到新版，原有设置全部保留，无需重新设置。"
    Pop $HintRepair

    ${NSD_CreateRadioButton} 6u 56u 100% 11u "卸载后重装 —— 清空数据再安装新版"
    Pop $RadioClean
    ${NSD_CreateLabel} 18u 68u 100% 11u "先彻底卸载并清除授权设备与密码，再安装新版，需要重新设置。"
    Pop $HintClean

    ${NSD_CreateRadioButton} 6u 82u 100% 11u "仅卸载 —— 从这台电脑移除 BtUnlock"
    Pop $RadioUninstall
    ${NSD_CreateLabel} 18u 94u 100% 11u "进入卸载向导（不会安装新版），服务、组件、密码与授权数据都会清除。"
    Pop $HintUninstall

    ${NSD_CreateLabel} 0 114u 100% 20u "修复安装覆盖到原目录并保留设置；卸载后重装可另选目录；$\r$\n选择「仅卸载」将进入卸载向导，不会出现安装页面。"
    Pop $ModeHint
    nsDialogs::Show
FunctionEnd

Function PageInstallModeLeave
    ${If} $IsInstalled == "1"
        ${NSD_GetState} $RadioUninstall $0
        ${If} $0 == 1
            StrCpy $InstallMode "2"
        ${Else}
            ${NSD_GetState} $RadioClean $0
            ${If} $0 == 1
                StrCpy $InstallMode "1"
            ${Else}
                StrCpy $InstallMode "0"
            ${EndIf}
        ${EndIf}

        ${If} $InstallMode == "2"
            ; 交给独立卸载器向导完成卸载，安装程序到此结束，绝不继续安装页面
            Call DoUninstallOnly
            Quit
        ${Else}
            ${If} $InstallMode == "0"
                StrCpy $INSTDIR "$DetectedInstallDir"
            ${EndIf}
        ${EndIf}
    ${EndIf}
FunctionEnd

; 仅卸载：调用独立卸载器的图形向导（确认 / 正在卸载 / 卸载完成，文案均为卸载）
; 卸载器缺失时做等价的静默兜底清理并给出结果提示
Function DoUninstallOnly
    IfFileExists "$DetectedInstallDir\uninstall.exe" 0 manual_uninstall_only
        ; 隐藏安装 / 维护窗口，屏幕上只保留卸载器向导
        HideWindow
        ExecWait '"$DetectedInstallDir\uninstall.exe"'
        Goto uninstall_only_done
    manual_uninstall_only:
        nsExec::Exec 'taskkill /IM BtUnlock.exe /F'
        nsExec::Exec 'taskkill /IM BtUnlockAgent.exe /F'
        nsExec::ExecToLog 'schtasks /End /TN "BtUnlockBootMonitor"'
        nsExec::ExecToLog 'schtasks /Delete /TN "BtUnlockBootMonitor" /F'
        nsExec::ExecToLog 'schtasks /Delete /TN "BtUnlockAutoStart" /F'
        DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BtUnlock"
        DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BluetoothLockWindow"
        nsExec::ExecToLog 'reg delete "HKCR\CLSID\${CLSID}" /f'
        nsExec::ExecToLog 'reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\${CLSID}" /f'
        Delete "$SMPROGRAMS\BtUnlock\BtUnlock.lnk"
        Delete "$SMPROGRAMS\BtUnlock\卸载 BtUnlock.lnk"
        RMDir "$SMPROGRAMS\BtUnlock"
        Delete "$DESKTOP\BtUnlock.lnk"
        RMDir /r "$APPDATA\BtUnlock"
        Delete "C://Users//Public//btunlock-cp.log"
        Delete "C://Users//Public//btunlock-boot.log"
        DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock"
        DeleteRegKey HKLM "Software\BtUnlock"
        RMDir /r "$DetectedInstallDir"
        System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, i 0, i 0)'
        MessageBox MB_OK|MB_ICONINFORMATION "BtUnlock v${APPVER} 已彻底卸载：后台服务、锁屏解锁组件、已保存密码、授权设备、设置、快捷方式与程序文件均已清除。"
    uninstall_only_done:
FunctionEnd

Section "BtUnlock 主程序、锁屏解锁组件与后台监控" SecMain
    SectionIn RO
    SetShellVarContext all

    ; 0. 仅卸载正常不会走到这里（维护页已移交给卸载器向导），兜底防止误执行安装
    StrCmp $InstallMode "2" 0 skip_uninstall_only
        Call DoUninstallOnly
        Quit
    skip_uninstall_only:

    ; 0. 卸载后重装：先彻底卸载现有版本及全部数据
    StrCmp $InstallMode "1" 0 skip_clean_reinstall
        IfFileExists "$DetectedInstallDir\uninstall.exe" 0 manual_clean
            ExecWait '"$DetectedInstallDir\uninstall.exe" /S'
            Goto clean_done
        manual_clean:
            nsExec::ExecToLog 'schtasks /End /TN "BtUnlockBootMonitor"'
            nsExec::ExecToLog 'schtasks /Delete /TN "BtUnlockBootMonitor" /F'
            nsExec::ExecToLog 'schtasks /Delete /TN "BtUnlockAutoStart" /F'
            nsExec::ExecToLog 'reg delete "HKCR\CLSID\${CLSID}" /f'
            nsExec::ExecToLog 'reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\${CLSID}" /f'
            RMDir /r "$APPDATA\BtUnlock"
            RMDir /r "$DetectedInstallDir"
        clean_done:
        ; 保留安装目录页里用户选定的 $INSTDIR，不再强制覆盖回默认目录
    skip_clean_reinstall:

    ; 1. 停止正在运行的旧实例
    nsExec::Exec 'taskkill /IM BtUnlock.exe /F'
    nsExec::Exec 'taskkill /IM BtUnlockAgent.exe /F'

    ; 2. 取消旧版客户端开机自启（解锁由后台监控完成，客户端不再自启）
    nsExec::Exec 'schtasks /Delete /TN "BtUnlockAutoStart" /F'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BtUnlock"

    ; 3. 复制文件
    SetOutPath "$INSTDIR"
    File "${STAGE}\BtUnlock.exe"
    File "${STAGE}\BtUnlock.dll"
    File "${STAGE}\BtUnlock.deps.json"
    File "${STAGE}\BtUnlock.runtimeconfig.json"
    File "${STAGE}\BtUnlockAgent.exe"
    File "${STAGE}\BtUnlockAgent.dll"
    File "${STAGE}\BtUnlockAgent.deps.json"
    File "${STAGE}\BtUnlockAgent.runtimeconfig.json"
    File "${STAGE}\BtUnlockCp.dll"
    File "${STAGE}\Microsoft.Windows.SDK.NET.dll"
    File "${STAGE}\WinRT.Runtime.dll"

    Delete "$INSTDIR\UsersPublicbtunlock-setup.log"

    ; 4. 凭据提供程序注册 + 保持系统默认锁屏壁纸（调用客户端内置安装例程，静默执行）
    ExecWait '"$INSTDIR\BtUnlock.exe" --install --silent' $0

    ; 5. 数据目录与权限
    CreateDirectory "$APPDATA\BtUnlock"
    nsExec::Exec 'icacls "$APPDATA\BtUnlock" /grant *S-1-5-18:(OI)(CI)F /grant *S-1-5-32-544:(OI)(CI)F /grant "$%USERNAME%:(OI)(CI)F" /T /Q'

    ; 6. 注册开机后台监控计划任务（SYSTEM、开机触发、无时长限制）
    ; 任务 XML 放在受保护的安装目录，避免用户可写的临时目录被替换后提权导入
    File "BtUnlockBootMonitor.xml"
    nsExec::ExecToStack 'schtasks /Create /TN "BtUnlockBootMonitor" /XML "$INSTDIR\BtUnlockBootMonitor.xml" /F'
    Pop $1
    Pop $2
    Push "create rc=$1 out=$2"
    Call FileWriteSetupLog
    nsExec::ExecToStack 'schtasks /Run /TN "BtUnlockBootMonitor"'
    Pop $1
    Pop $2
    Push "run rc=$1 out=$2"
    Call FileWriteSetupLog
    nsExec::ExecToStack 'schtasks /Query /TN "BtUnlockBootMonitor" /FO LIST'
    Pop $1
    Pop $2
    Push "query rc=$1 out=$2"
    Call FileWriteSetupLog

    ; 7. 快捷方式：显式指定图标文件，避免桌面 / 开始菜单出现默认白图标或沿用旧版图标缓存
    CreateDirectory "$SMPROGRAMS\BtUnlock"
    CreateShortCut "$SMPROGRAMS\BtUnlock\BtUnlock.lnk" "$INSTDIR\BtUnlock.exe" "" "$INSTDIR\BtUnlock.exe" 0
    CreateShortCut "$SMPROGRAMS\BtUnlock\卸载 BtUnlock.lnk" "$INSTDIR\uninstall.exe" "" "$INSTDIR\uninstall.exe" 0
    CreateShortCut "$DESKTOP\BtUnlock.lnk" "$INSTDIR\BtUnlock.exe" "" "$INSTDIR\BtUnlock.exe" 0
    ; 通知 Shell 关联与图标缓存已变化，桌面与任务栏立即刷新为新图标
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, i 0, i 0)'

    ; 7.5 清理旧版 32 位视图登记
    DeleteRegKey HKLM "SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock"
    DeleteRegKey HKLM "SOFTWARE\WOW6432Node\BtUnlock"

    ; 8. 卸载程序与「应用和功能」登记
    WriteUninstaller "$INSTDIR\uninstall.exe"
    WriteRegStr HKLM "Software\BtUnlock" "InstallDir" "$INSTDIR"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "DisplayName" "BtUnlock 手机蓝牙解锁电脑 ${APPVER}"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "DisplayVersion" "${APPVER}"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "Publisher" "${PUBLISHER}"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "DisplayIcon" "$INSTDIR\BtUnlock.exe"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "InstallLocation" "$INSTDIR"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "UninstallString" '"$INSTDIR\uninstall.exe"'
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "InstallDate" "20261224"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "URLInfoAbout" "${PROJECT_URL}"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "URLUpdateInfo" "${PROJECT_URL}/releases"
    WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "NoModify" 1
    WriteRegDWORD HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "NoRepair" 1
SectionEnd

Section "Uninstall"
    SetShellVarContext all
    SetRegView 64

    ; 1. 停止进程与计划任务
    nsExec::Exec 'taskkill /IM BtUnlock.exe /F'
    nsExec::Exec 'taskkill /IM BtUnlockAgent.exe /F'
    nsExec::ExecToLog 'schtasks /End /TN "BtUnlockBootMonitor"'
    nsExec::ExecToLog 'schtasks /Delete /TN "BtUnlockBootMonitor" /F'
    nsExec::ExecToLog 'schtasks /Delete /TN "BtUnlockAutoStart" /F'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BtUnlock"
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BluetoothLockWindow"

    ; 2. 调用客户端卸载例程：移除凭据提供程序、恢复锁屏壁纸、清除加密凭据/配置
    IfFileExists "$INSTDIR\BtUnlock.exe" 0 skip_app_uninstall
        ExecWait '"$INSTDIR\BtUnlock.exe" --uninstall --silent'
    skip_app_uninstall:

    ; 3. 兜底清理注册表
    nsExec::ExecToLog 'reg delete "HKCR\CLSID\${CLSID}" /f'
    nsExec::ExecToLog 'reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\${CLSID}" /f'

    ; 4. 删除数据、日志、快捷方式与程序文件
    RMDir /r "$APPDATA\BtUnlock"
    Delete "C://Users//Public//btunlock-cp.log"
    Delete "C://Users//Public//btunlock-boot.log"
    Delete "$SMPROGRAMS\BtUnlock\BtUnlock.lnk"
    Delete "$SMPROGRAMS\BtUnlock\卸载 BtUnlock.lnk"
    RMDir "$SMPROGRAMS\BtUnlock"
    Delete "$DESKTOP\BtUnlock.lnk"
    ; 刷新 Shell 图标缓存，避免卸载后桌面 / 任务栏残留已失效图标
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, i 0, i 0)'

    RMDir /r "$INSTDIR"

    DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock"
    DeleteRegKey HKLM "Software\BtUnlock"
SectionEnd
