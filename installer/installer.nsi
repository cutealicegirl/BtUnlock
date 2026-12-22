Unicode true

!include "MUI2.nsh"
!include "LogicLib.nsh"

!define APPNAME "BtUnlock"
!define APPVER "1.1.2"
!define PUBLISHER "BtUnlock"
!define STAGE "..\dist\stage"
!define CLSID "{7E6F3A41-9C2B-4D8E-B1A5-2F0C8D4E7A19}"

Name "BtUnlock 手机蓝牙解锁电脑"
OutFile "..\dist\BtUnlock-Setup-${APPVER}.exe"
InstallDir "$PROGRAMFILES64\BtUnlock"
InstallDirRegKey HKLM "Software\BtUnlock" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma

VIProductVersion "1.1.2.0"
VIAddVersionKey /LANG=2052 "ProductName" "BtUnlock 手机蓝牙解锁电脑"
VIAddVersionKey /LANG=2052 "FileDescription" "BtUnlock 安装程序"
VIAddVersionKey /LANG=2052 "CompanyName" "${PUBLISHER}"
VIAddVersionKey /LANG=2052 "FileVersion" "${APPVER}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${APPVER}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "MIT License"

!define MUI_ICON "..\src\BtUnlock.App\Assets\app.ico"
!define MUI_UNICON "..\src\BtUnlock.App\Assets\app.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN "$INSTDIR\BtUnlock.exe"
!define MUI_FINISHPAGE_RUN_TEXT "立即启动 BtUnlock 客户端"
!define MUI_FINISHPAGE_LINK "开源项目：https://github.com/cutealicegirl/BtUnlock"
!define MUI_FINISHPAGE_LINK_LOCATION "https://github.com/cutealicegirl/BtUnlock"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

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
    ; 需要 .NET 8 桌面运行时
    FindFirst $0 $1 "$PROGRAMFILES64\dotnet\shared\Microsoft.WindowsDesktop.App\8.*"
    FindClose $0
    StrCmp $1 "" no_dotnet
    Goto dotnet_ok
no_dotnet:
    MessageBox MB_OK|MB_ICONSTOP ".NET 8 桌面运行时未安装。$\r$\n请先安装 .NET 8 Desktop Runtime (x64) 后再运行本安装程序。$\r$\nhttps://dotnet.microsoft.com/download/dotnet/8.0"
    Abort
dotnet_ok:
FunctionEnd

Section "BtUnlock 主程序、锁屏解锁组件与后台监控" SecMain
    SectionIn RO
    SetShellVarContext all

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

    ; 4. 凭据提供程序注册 + 锁屏提示（调用客户端内置安装例程，静默执行）
    ExecWait '"$INSTDIR\BtUnlock.exe" --install --silent' $0

    ; 5. 数据目录与权限
    CreateDirectory "$APPDATA\BtUnlock"
    nsExec::Exec 'icacls "$APPDATA\BtUnlock" /grant "$%USERNAME%:(OI)(CI)F" /T /Q'

    ; 6. 注册开机后台监控计划任务（SYSTEM、开机触发、无时长限制）
    InitPluginsDir
    File "/oname=$PLUGINSDIR\BtUnlockBootMonitor.xml" "BtUnlockBootMonitor.xml"
    nsExec::ExecToStack 'schtasks /Create /TN "BtUnlockBootMonitor" /XML "$PLUGINSDIR\BtUnlockBootMonitor.xml" /F'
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

    ; 7. 快捷方式
    CreateDirectory "$SMPROGRAMS\BtUnlock"
    CreateShortCut "$SMPROGRAMS\BtUnlock\BtUnlock.lnk" "$INSTDIR\BtUnlock.exe" "" "$INSTDIR\BtUnlock.exe" 0
    CreateShortCut "$SMPROGRAMS\BtUnlock\卸载 BtUnlock.lnk" "$INSTDIR\uninstall.exe"
    CreateShortCut "$DESKTOP\BtUnlock.lnk" "$INSTDIR\BtUnlock.exe"

    ; 7.5 清理旧版 32 位视图登记
    DeleteRegKey HKLM "SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock"
    DeleteRegKey HKLM "SOFTWARE\WOW6432Node\BtUnlock"

    ; 8. 卸载程序与「应用和功能」登记
    WriteUninstaller "$INSTDIR\uninstall.exe"
    WriteRegStr HKLM "Software\BtUnlock" "InstallDir" "$INSTDIR"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "DisplayName" "BtUnlock 手机蓝牙解锁电脑"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "DisplayVersion" "${APPVER}"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "Publisher" "${PUBLISHER}"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "DisplayIcon" "$INSTDIR\BtUnlock.exe"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "InstallLocation" "$INSTDIR"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "UninstallString" '"$INSTDIR\uninstall.exe"'
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "QuietUninstallString" '"$INSTDIR\uninstall.exe" /S'
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "InstallDate" "20261223"
    WriteRegStr HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "URLInfoAbout" "https://github.com/cutealicegirl/BtUnlock"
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

    RMDir /r "$INSTDIR"

    DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock"
    DeleteRegKey HKLM "Software\BtUnlock"
SectionEnd
