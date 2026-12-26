Unicode true

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "nsDialogs.nsh"

!define APPNAME "BtUnlock"
!define APPVER "8.0.1"
!define PUBLISHER "BtUnlock"
!define STAGE "..\dist\stage"
!define CLSID "{7E6F3A41-9C2B-4D8E-B1A5-2F0C8D4E7A19}"
!define PROJECT_URL "https://github.com/cutealicegirl/BtUnlock"
; 微软官方 .NET 10 Desktop Runtime (x64) 直链；仅在用户同意且本机缺失时下载，下载后校验微软数字签名
!define DOTNET10_VER "10.0.16"
!define DOTNET10_EXE "windowsdesktop-runtime-${DOTNET10_VER}-win-x64.exe"
!define DOTNET10_URL "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/${DOTNET10_VER}/${DOTNET10_EXE}"

Name "BtUnlock ${APPVER}"
; 安装程序窗口兼用于维护（修复 / 重装 / 卸载），标题不写死「安装」以免卸载流程出现安装文案；
; 各模式的窗口标题在 .onGUIInit / un.onGUIInit 与自定义页面中按实际流程动态设置
Caption "BtUnlock ${APPVER}"
!ifndef OUTFILE_OVERRIDE
    !define OUTFILE_OVERRIDE "..\dist\BtUnlock-Setup-${APPVER}.exe"
!endif
OutFile "${OUTFILE_OVERRIDE}"
InstallDir "$PROGRAMFILES64\BtUnlock"
InstallDirRegKey HKLM "Software\BtUnlock" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
; 64 MB 字典在 solid LZMA 下进一步压缩自包含运行时，安装期内存开销可控
SetCompressorDictSize 64

VIProductVersion "8.0.1.0"
VIAddVersionKey /LANG=2052 "ProductName" "BtUnlock"
VIAddVersionKey /LANG=2052 "FileDescription" "BtUnlock 安装程序"
VIAddVersionKey /LANG=2052 "CompanyName" "${PUBLISHER}"
VIAddVersionKey /LANG=2052 "FileVersion" "${APPVER}"
VIAddVersionKey /LANG=2052 "ProductVersion" "${APPVER}"
VIAddVersionKey /LANG=2052 "LegalCopyright" "MIT License"

!define MUI_ICON "..\src\BtUnlock.App\Assets\app.ico"
!define MUI_UNICON "..\src\BtUnlock.App\Assets\app.ico"
; 与主界面一致的浅色绿主题：自定义页眉、欢迎/完成页侧栏与正文文字色
!define MUI_HEADERIMAGE
!define MUI_HEADERIMAGE_BITMAP "art\header.bmp"
!define MUI_HEADERIMAGE_UNBITMAP "art\header.bmp"
!define MUI_WELCOMEFINISHPAGE_BITMAP "art\welcome.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "art\welcome-un.bmp"
!define MUI_TEXTCOLOR "111827"
!define MUI_BGCOLOR "FFFFFF"
!define MUI_ABORTWARNING
!define MUI_UNABORTWARNING
!define MUI_ABORTWARNING_TEXT "确定退出安装？"
!define MUI_UNABORTWARNING_TEXT "确定退出卸载？"
!define MUI_CUSTOMFUNCTION_GUIINIT OnGuiInit
!define MUI_CUSTOMFUNCTION_UNGUIINIT un.GuiInit
!define MUI_FINISHPAGE_RUN "$INSTDIR\BtUnlock.exe"
!define MUI_FINISHPAGE_RUN_TEXT "打开 BtUnlock"
!define MUI_WELCOMEPAGE_TITLE "BtUnlock v${APPVER}"
!define MUI_WELCOMEPAGE_TEXT "手机放在电脑旁时，可在锁屏界面点「解锁」；手机拿走后自动锁屏。$\r$\n仅用于个人电脑，请勿用于公用电脑或存放重要资料的电脑。"
!define MUI_FINISHPAGE_TITLE "安装完成"
!define MUI_FINISHPAGE_TEXT "已安装 BtUnlock v${APPVER}，后台检测已启动。$\r$\n接下来打开主程序，授权手机并保存 Windows 登录密码。"
!define MUI_FINISHPAGE_LINK "GitHub 项目主页"
!define MUI_FINISHPAGE_LINK_LOCATION "${PROJECT_URL}"

Var /GLOBAL IsInstalled
Var /GLOBAL InstalledVersion
Var /GLOBAL DetectedInstallDir
Var /GLOBAL LegacyCustomDir
Var /GLOBAL InstallMode
Var /GLOBAL ModeDialog
Var /GLOBAL ModeTitle
Var /GLOBAL ModeStatus
Var /GLOBAL HintRepair
Var /GLOBAL HintClean
Var /GLOBAL HintUninstall
Var /GLOBAL RadioRepair
Var /GLOBAL RadioClean
Var /GLOBAL RadioUninstall
Var /GLOBAL CleanDialog
Var /GLOBAL CleanTitle
Var /GLOBAL CleanHint
; 仅用于安装/卸载对话框视觉与进度反馈，不参与任何业务逻辑
Var /GLOBAL CleanProgress
Var /GLOBAL CleanStepLabel
Var /GLOBAL CleanPctLabel
Var /GLOBAL CleanUiEnabled
Var /GLOBAL MsgBuf
Var /GLOBAL BmpHandle
Var /GLOBAL FontTitle
Var /GLOBAL FontBody
Var /GLOBAL FontSmall
Var /GLOBAL FontStatus
Var /GLOBAL FontDetail
Var /GLOBAL FontBold
Var /GLOBAL FontModeTitle
Var /GLOBAL FontModeBody
Var /GLOBAL FontModeSmall
Var /GLOBAL UiDpi
Var /GLOBAL HasDotNet10
Var /GLOBAL DotNetRoot
Var /GLOBAL RtFind
Var /GLOBAL RtName

; 首次安装：欢迎页 → 安装；已安装：维护方式页 → 按选择进入清理/卸载或安装，绝不混用文案
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreWelcome
!insertmacro MUI_PAGE_WELCOME
Page custom PageInstallMode PageInstallModeLeave
Page custom PageDotNetRuntime
Page custom PageCleanReinstall PageCleanReinstallLeave
Page custom PageUninstallOnly PageUninstallOnlyLeave
; 不再提供安装目录选择页：固定安装到 $PROGRAMFILES64\BtUnlock，旧自定义目录由安装器自动清理
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreInstFiles
!define MUI_PAGE_CUSTOMFUNCTION_SHOW ShowInstFiles
!insertmacro MUI_PAGE_INSTFILES
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreFinish
!insertmacro MUI_PAGE_FINISH

; 独立卸载器：确认 → 正在卸载 → 卸载完成（全部使用卸载文案）
!define MUI_UNCONFIRMPAGE_TEXT_TOP "卸载 BtUnlock v${APPVER} 及全部数据。"
!define MUI_UNCONFIRMPAGE_TEXT_LOCATION "卸载目录: "
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.ShowUnConfirm
!insertmacro MUI_UNPAGE_CONFIRM
!define MUI_PAGE_CUSTOMFUNCTION_SHOW un.ShowUnInstFiles
!insertmacro MUI_UNPAGE_INSTFILES
; MUI2 在每次页面声明后会自动清空 MUI_FINISHPAGE_* 定义，
; 因此卸载完成页不会继承安装页的「打开 BtUnlock」勾选项
!define MUI_FINISHPAGE_TITLE "卸载完成"
!define MUI_FINISHPAGE_TEXT "BtUnlock v${APPVER} 已卸载，程序与数据已清除。"
!define MUI_FINISHPAGE_LINK "GitHub 项目主页"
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
    ; 高 DPI 感知：避免整窗被系统缩放成模糊位图
    System::Call 'user32::SetProcessDPIAware()'
    SetRegView 64
    SetShellVarContext all

    ; 检测当前安装状态，决定全新安装 / 修复安装 / 卸载后重装 / 仅卸载
    StrCpy $IsInstalled "0"
    StrCpy $InstalledVersion ""
    StrCpy $InstallMode "0"
    StrCpy $INSTDIR "$PROGRAMFILES64\BtUnlock"
    StrCpy $LegacyCustomDir ""
    ReadRegStr $InstalledVersion HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock" "DisplayVersion"
    ReadRegStr $DetectedInstallDir HKLM "Software\BtUnlock" "InstallDir"
    StrCmp $DetectedInstallDir "" det_dir_empty
    StrCmp $DetectedInstallDir "$INSTDIR" det_dir_done
        ; 旧版使用了自定义安装目录：记录后统一迁回标准目录，不再让用户选择目录
        StrCpy $LegacyCustomDir "$DetectedInstallDir"
        Goto det_dir_done
det_dir_empty:
    StrCpy $DetectedInstallDir "$INSTDIR"
det_dir_done:
    IfFileExists "$DetectedInstallDir\BtUnlock.exe" 0 not_installed
        StrCpy $IsInstalled "1"
        StrCmp $InstalledVersion "" 0 not_installed
            StrCpy $InstalledVersion "旧版"
not_installed:
    ; 在任何系统改动与旧版清理之前，先只读检测 64 位 .NET 10 桌面运行时
    Call DetectDotNet10Desktop
FunctionEnd

; 通过已安装的 dotnet 根目录枚举 shared\Microsoft.WindowsDesktop.App 下的 10.* 版本目录。
; 不依赖 PATH，兼容自定义安装位置；检测失败一律按「未安装」处理（fail-closed）。
Function DetectDotNet10Desktop
    StrCpy $HasDotNet10 "0"
    StrCpy $DotNetRoot ""
    ReadRegStr $DotNetRoot HKLM "SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedhost" "Path"
    ${If} $DotNetRoot == ""
        StrCpy $DotNetRoot "$PROGRAMFILES64\dotnet"
    ${EndIf}
    IfFileExists "$DotNetRoot\shared\Microsoft.WindowsDesktop.App" 0 rt_detect_done
    FindFirst $RtFind $RtName "$DotNetRoot\shared\Microsoft.WindowsDesktop.App\*"
rt_detect_loop:
    StrCmp $RtName "" rt_detect_close
    StrCpy $0 $RtName 3
    ${If} $0 == "10."
        StrCpy $HasDotNet10 "1"
        Goto rt_detect_close
    ${EndIf}
    FindNext $RtFind $RtName
    Goto rt_detect_loop
rt_detect_close:
    FindClose $RtFind
rt_detect_done:
    Push "dotnet10 x64 desktop=$HasDotNet10 root=$DotNetRoot"
    Call FileWriteSetupLog
FunctionEnd

; 缺失运行时的说明与授权页：位于所有系统改动、清理旧版之前
Function PageDotNetRuntime
    ${If} $HasDotNet10 == "1"
        Abort
    ${EndIf}
    ; 仅卸载不需要运行 BtUnlock，不强迫安装运行时
    ${If} $InstallMode == "2"
        Abort
    ${EndIf}
    IfSilent 0 rt_ask
        ; 静默安装无法取得用户同意，直接返回非零错误码，不改动系统和现有版本
        Push "silent install aborted: missing .NET 10 Desktop Runtime x64"
        Call FileWriteSetupLog
        SetErrorLevel 1603
        Quit
rt_ask:
    MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON1 \
        "这台电脑还没有安装 Microsoft .NET 10 桌面运行时（64 位），BtUnlock 需要它才能启动。$\r$\n$\r$\n是否同意从微软官网下载并安装？$\r$\n如果取消、下载失败或无法联网，本次安装会停止，现有版本保持不变。" \
        IDNO rt_cancel
    Call InstallDotNet10Runtime
    Abort
rt_cancel:
    Push "user declined .NET 10 Desktop Runtime install"
    Call FileWriteSetupLog
    SetErrorLevel 1602
    Quit
FunctionEnd

Function InstallDotNet10Runtime
    DetailPrint "正在从微软官网下载 .NET 10 桌面运行时…"
    NSISdl::download "${DOTNET10_URL}" "$PLUGINSDIR\${DOTNET10_EXE}"
    Pop $0
    ${If} $0 != "success"
        Push "dotnet download failed: $0"
        Call FileWriteSetupLog
        Goto rt_fail_network
    ${EndIf}

    ; 核验微软 Authenticode 数字签名，未通过签名校验的安装包绝不执行
    DetailPrint "正在校验微软数字签名…"
    nsExec::ExecToStack 'powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\verify-dotnet.ps1" "$PLUGINSDIR\${DOTNET10_EXE}"'
    Pop $0
    Pop $1
    Push "dotnet signature verify rc=$1 out=$0"
    Call FileWriteSetupLog
    ${If} $1 != "0"
        Goto rt_fail_signature
    ${EndIf}

    DetailPrint "正在安装 .NET 10 桌面运行时…"
    ExecWait '"$PLUGINSDIR\${DOTNET10_EXE}" /install /quiet /norestart' $0
    Push "dotnet runtime install rc=$0"
    Call FileWriteSetupLog
    ${If} $0 != "0"
    ${AndIf} $0 != "3010"
        Goto rt_fail_install
    ${EndIf}

    Call DetectDotNet10Desktop
    ${If} $HasDotNet10 != "1"
        Goto rt_fail_install
    ${EndIf}
    Return

rt_fail_network:
    MessageBox MB_OK|MB_ICONSTOP "无法从微软官网下载 .NET 10 桌面运行时，请检查网络后重试。$\r$\n本次安装已停止，现有版本保持不变。"
    SetErrorLevel 1603
    Quit
rt_fail_signature:
    MessageBox MB_OK|MB_ICONSTOP "下载文件的微软数字签名校验未通过，已停止安装。$\r$\n请从微软官网手动安装 .NET 10 桌面运行时（64 位）后重试。"
    SetErrorLevel 1603
    Quit
rt_fail_install:
    MessageBox MB_OK|MB_ICONSTOP ".NET 10 桌面运行时安装失败或未生效。$\r$\n请从微软官网手动安装 .NET 10 桌面运行时（64 位）后重试，本次安装已停止，现有版本保持不变。"
    SetErrorLevel 1603
    Quit
FunctionEnd

; 升级清理：先停服务和程序，再清空旧版安装目录根文件（含自包含 .NET 运行时 DLL），
; 配置和授权设备位于 %ProgramData%\BtUnlock，完全不受影响。
Function RemoveStaleProgramFiles
    FindFirst $0 $1 "$INSTDIR\*"
stale_loop:
    StrCmp $1 "" stale_done
    StrCmp $1 "." stale_next
    StrCmp $1 ".." stale_next
    Delete /REBOOTOK "$INSTDIR\$1"
stale_next:
    FindNext $0 $1
    Goto stale_loop
stale_done:
    FindClose $0
FunctionEnd

Function un.onInit
    System::Call 'user32::SetProcessDPIAware()'
FunctionEnd

; 仅界面美化：按实际 DPI 缩放字体，统一字号，隐藏 NSIS 默认水印
Function InitInstallerUi
    System::Call 'user32::GetDC(i0)i.r1'
    System::Call 'gdi32::GetDeviceCaps(i$1, i88)i.r0'
    System::Call 'user32::ReleaseDC(i0, i$1)'
    StrCpy $UiDpi $0
    ; NSIS CreateFont 的高度参数已是「磅值」，内部会按系统 DPI 换算为像素；
    ; 这里绝不能再乘 UiDpi/96，否则高 DPI 下字体被二次放大。
    CreateFont $FontTitle  "Microsoft YaHei UI" 14 700
    CreateFont $FontBody   "Microsoft YaHei UI" 12 400
    CreateFont $FontSmall  "Microsoft YaHei UI" 11 400
    ; 安装/卸载进度页状态行（1006）与文件枚举详情列表（1016）采用通行小字号
    CreateFont $FontStatus "Microsoft YaHei UI" 8 400
    CreateFont $FontDetail "Microsoft YaHei UI" 7 400
    CreateFont $FontBold   "Microsoft YaHei UI" 12 700
    ; 「选择操作」页专用小字号，配合更高的控件高度避免高 DPI 下裁切或拥挤
    CreateFont $FontModeTitle "Microsoft YaHei UI" 11 700
    CreateFont $FontModeBody  "Microsoft YaHei UI" 9 400
    CreateFont $FontModeSmall "Microsoft YaHei UI" 9 400
    System::Alloc 128
    Pop $MsgBuf
    GetDlgItem $0 $HWNDPARENT 1028
    ShowWindow $0 ${SW_HIDE}
FunctionEnd

Function un.InitInstallerUi
    System::Call 'user32::GetDC(i0)i.r1'
    System::Call 'gdi32::GetDeviceCaps(i$1, i88)i.r0'
    System::Call 'user32::ReleaseDC(i0, i$1)'
    StrCpy $UiDpi $0
    ; 与安装向导一致：CreateFont 直接按磅值创建，由系统自动完成 DPI 换算
    CreateFont $FontTitle  "Microsoft YaHei UI" 14 700
    CreateFont $FontBody   "Microsoft YaHei UI" 12 400
    CreateFont $FontSmall  "Microsoft YaHei UI" 11 400
    CreateFont $FontStatus "Microsoft YaHei UI" 8 400
    CreateFont $FontDetail "Microsoft YaHei UI" 7 400
    CreateFont $FontBold   "Microsoft YaHei UI" 12 700
    GetDlgItem $0 $HWNDPARENT 1028
    ShowWindow $0 ${SW_HIDE}
FunctionEnd

Function OnGuiInit
    InitPluginsDir
    File "/oname=$PLUGINSDIR\icon-mode.bmp" "art\icon-mode.bmp"
    File "/oname=$PLUGINSDIR\icon-clean.bmp" "art\icon-clean.bmp"
    File "/oname=$PLUGINSDIR\icon-uninstall.bmp" "art\icon-uninstall.bmp"
    File "/oname=$PLUGINSDIR\opt-repair.bmp" "art\opt-repair.bmp"
    File "/oname=$PLUGINSDIR\opt-clean.bmp" "art\opt-clean.bmp"
    File "/oname=$PLUGINSDIR\opt-uninstall.bmp" "art\opt-uninstall.bmp"
    File "/oname=$PLUGINSDIR\verify-dotnet.ps1" "verify-dotnet.ps1"
    Call InitInstallerUi
    ; 窗口标题只写当前流程名称，不把「卸载」误标成「安装」
    ${If} $IsInstalled == "1"
        System::Call 'user32::SendMessageW(i$HWNDPARENT, i${WM_SETTEXT}, i0, w "BtUnlock ${APPVER} 维护向导")'
    ${Else}
        System::Call 'user32::SendMessageW(i$HWNDPARENT, i${WM_SETTEXT}, i0, w "BtUnlock ${APPVER} 安装向导")'
    ${EndIf}
FunctionEnd

Function un.GuiInit
    Call un.InitInstallerUi
    System::Call 'user32::SendMessageW(i$HWNDPARENT, i${WM_SETTEXT}, i0, w "BtUnlock ${APPVER} 卸载向导")'
FunctionEnd

; 长步骤期间分派 Windows 消息，让进度条与状态文字实时刷新（不改变任何业务步骤）
; 全部显式调用 Unicode（W）版本 API：System::Call 对不带 A/W 后缀的函数名会回退到 ANSI 版，
; 在 Unicode 安装包中会造成中文消息被错误转换、显示成乱码
Function UiPump
    ${If} $CleanUiEnabled != "1"
        Return
    ${EndIf}
    Push $0
    ${If} $CleanProgress != ""
        System::Call 'user32::InvalidateRectW(i$CleanProgress, i0, i1)'
    ${EndIf}
    ${If} $CleanStepLabel != ""
        System::Call 'user32::InvalidateRectW(i$CleanStepLabel, i0, i1)'
    ${EndIf}
    ${If} $CleanPctLabel != ""
        System::Call 'user32::InvalidateRectW(i$CleanPctLabel, i0, i1)'
    ${EndIf}
    System::Call 'user32::PeekMessageW(i$MsgBuf, i0, i0, i0, i1)i.r0'
ui_pump_loop:
    ${If} $0 != 0
        System::Call 'user32::TranslateMessage(i$MsgBuf)'
        System::Call 'user32::DispatchMessageW(i$MsgBuf)'
        System::Call 'user32::PeekMessageW(i$MsgBuf, i0, i0, i0, i1)i.r0'
        Goto ui_pump_loop
    ${EndIf}
    ${If} $CleanDialog != ""
        System::Call 'user32::UpdateWindow(i$CleanDialog)'
    ${EndIf}
    Pop $0
FunctionEnd

; 入栈顺序：先状态文字，后进度百分比
; 用 SendMessageW + w 类型显式传 UTF-16 字符串，确保中文步骤名称在任何区域设置下都不乱码
Function CleanProgressStep
    Pop $0
    Pop $1
    ${If} $CleanUiEnabled == "1"
        ${If} $CleanStepLabel != ""
            System::Call 'user32::SendMessageW(i$CleanStepLabel, i${WM_SETTEXT}, i0, w "$1")'
        ${EndIf}
        ${If} $CleanPctLabel != ""
            System::Call 'user32::SendMessageW(i$CleanPctLabel, i${WM_SETTEXT}, i0, w "$0%")'
        ${EndIf}
        ${If} $CleanProgress != ""
            ${NSD_ProgressBar_SetPos} $CleanProgress $0
        ${EndIf}
        Call UiPump
    ${EndIf}
FunctionEnd

; 重排 MUI2 内建安装/卸载进度页：NSIS 默认模板在 DPI 缩放下会把状态文字（1006）
; 压到进度条（1004）上，造成「进度条文字叠字/看不清」。按实际 DPI 重新分配
; 状态文字 → 进度条 → 显示详情按钮 → 详情列表的纵向位置，并隐藏默认水印
Function LayoutInstFilesPage
    FindWindow $R0 "#32770" "" $HWNDPARENT
    ${If} $R0 == 0
        Return
    ${EndIf}
    GetDlgItem $R1 $R0 1028
    ShowWindow $R1 ${SW_HIDE}
    GetDlgItem $R1 $HWNDPARENT 1028
    ShowWindow $R1 ${SW_HIDE}

    System::Call '*(i0, i0, i0, i0)p.s'
    Pop $8
    System::Call 'user32::GetClientRect(i$R0, p$8)i.r1'
    System::Call '*$8(i .r5, i .r4, i .R6, i .R7)'
    System::Free $8

    IntOp $9 14 * $UiDpi
    IntOp $9 $9 / 96
    IntOp $R3 8 * $UiDpi
    IntOp $R3 $R3 / 96
    IntOp $R4 24 * $UiDpi
    IntOp $R4 $R4 / 96
    IntOp $R5 6 * $UiDpi
    IntOp $R5 $R5 / 96
    IntOp $R8 $R3 + $R4
    IntOp $R8 $R8 + $R5
    IntOp $R2 14 * $UiDpi
    IntOp $R2 $R2 / 96
    IntOp $R6 $R6 - $9
    IntOp $R6 $R6 - $9
    ${If} $R6 < 40
        StrCpy $R6 "40"
    ${EndIf}

    ; 状态文字（独立一行，位于进度条上方；小号常规黑字，SS_SINGLELINE|SS_ENDELLIPSIS 避免长路径硬截断成半字）
    GetDlgItem $R1 $R0 1006
    System::Call 'user32::GetWindowLongW(i$R1, i-16)i.r1'
    IntOp $1 $1 | 0x4000
    System::Call 'user32::SetWindowLongW(i$R1, i-16, i$1)i.r0'
    System::Call 'user32::SetWindowPos(i$R1, i0, i$9, i$R3, i$R6, i$R4, i116)'
    System::Call 'user32::SendMessageW(i$R1, i${WM_SETFONT}, i$FontStatus, i1)'
    ; 进度条
    GetDlgItem $R1 $R0 1004
    System::Call 'user32::SetWindowPos(i$R1, i0, i$9, i$R8, i$R6, i$R2, i20)'

    ; 显示详情按钮
    IntOp $R3 $R8 + $R2
    IntOp $R3 $R3 + $R5
    IntOp $R4 20 * $UiDpi
    IntOp $R4 $R4 / 96
    IntOp $R2 72 * $UiDpi
    IntOp $R2 $R2 / 96
    GetDlgItem $R1 $R0 1027
    System::Call 'user32::SetWindowPos(i$R1, i0, i$9, i$R3, i$R2, i$R4, i20)'

    ; 详情列表
    IntOp $R3 $R3 + $R4
    IntOp $R3 $R3 + $R5
    IntOp $R4 $R7 - $R3
    IntOp $R4 $R4 - $9
    ${If} $R4 < 20
        StrCpy $R4 "20"
    ${EndIf}
    GetDlgItem $R1 $R0 1016
    System::Call 'user32::SetWindowPos(i$R1, i0, i$9, i$R3, i$R6, i$R4, i20)'
    System::Call 'user32::InvalidateRectW(i$R0, i0, i1)'
FunctionEnd

Function un.LayoutInstFilesPage
    FindWindow $R0 "#32770" "" $HWNDPARENT
    ${If} $R0 == 0
        Return
    ${EndIf}
    GetDlgItem $R1 $R0 1028
    ShowWindow $R1 ${SW_HIDE}
    GetDlgItem $R1 $HWNDPARENT 1028
    ShowWindow $R1 ${SW_HIDE}

    System::Call '*(i0, i0, i0, i0)p.s'
    Pop $8
    System::Call 'user32::GetClientRect(i$R0, p$8)i.r1'
    System::Call '*$8(i .r5, i .r4, i .R6, i .R7)'
    System::Free $8

    IntOp $9 14 * $UiDpi
    IntOp $9 $9 / 96
    IntOp $R3 8 * $UiDpi
    IntOp $R3 $R3 / 96
    IntOp $R4 24 * $UiDpi
    IntOp $R4 $R4 / 96
    IntOp $R5 6 * $UiDpi
    IntOp $R5 $R5 / 96
    IntOp $R8 $R3 + $R4
    IntOp $R8 $R8 + $R5
    IntOp $R2 14 * $UiDpi
    IntOp $R2 $R2 / 96
    IntOp $R6 $R6 - $9
    IntOp $R6 $R6 - $9
    ${If} $R6 < 40
        StrCpy $R6 "40"
    ${EndIf}

    GetDlgItem $R1 $R0 1006
    System::Call 'user32::GetWindowLongW(i$R1, i-16)i.r1'
    IntOp $1 $1 | 0x4000
    System::Call 'user32::SetWindowLongW(i$R1, i-16, i$1)i.r0'
    System::Call 'user32::SetWindowPos(i$R1, i0, i$9, i$R3, i$R6, i$R4, i116)'
    System::Call 'user32::SendMessageW(i$R1, i${WM_SETFONT}, i$FontStatus, i1)'
    GetDlgItem $R1 $R0 1004
    System::Call 'user32::SetWindowPos(i$R1, i0, i$9, i$R8, i$R6, i$R2, i20)'

    IntOp $R3 $R8 + $R2
    IntOp $R3 $R3 + $R5
    IntOp $R4 20 * $UiDpi
    IntOp $R4 $R4 / 96
    IntOp $R2 72 * $UiDpi
    IntOp $R2 $R2 / 96
    GetDlgItem $R1 $R0 1027
    System::Call 'user32::SetWindowPos(i$R1, i0, i$9, i$R3, i$R2, i$R4, i20)'

    IntOp $R3 $R3 + $R4
    IntOp $R3 $R3 + $R5
    IntOp $R4 $R7 - $R3
    IntOp $R4 $R4 - $9
    ${If} $R4 < 20
        StrCpy $R4 "20"
    ${EndIf}
    GetDlgItem $R1 $R0 1016
    System::Call 'user32::SetWindowPos(i$R1, i0, i$9, i$R3, i$R6, i$R4, i20)'
    System::Call 'user32::InvalidateRectW(i$R0, i0, i1)'
FunctionEnd

Function ShowInstFiles
    Call LayoutInstFilesPage
    FindWindow $0 "#32770" "" $HWNDPARENT
    GetDlgItem $1 $0 1006
    System::Call 'user32::SendMessageW(i$1, i${WM_SETFONT}, i$FontStatus, i1)'
    ; 状态行会被 NSIS 高频刷新（逐文件滚动），必须不透明背景，否则旧字形不被擦除、叠画成乱码
    SetCtlColors $1 111827 FFFFFF
    ; 文件路径枚举详情列表（1016）比状态行再小一号，避免长路径字号过大、排版拥挤
    GetDlgItem $1 $0 1016
    System::Call 'user32::SendMessageW(i$1, i${WM_SETFONT}, i$FontDetail, i1)'
FunctionEnd

Function un.ShowUnConfirm
    FindWindow $0 "#32770" "" $HWNDPARENT
    GetDlgItem $1 $0 1028
    ShowWindow $1 ${SW_HIDE}
    GetDlgItem $1 $0 1006
    SendMessage $1 ${WM_SETFONT} $FontBody 0
    SetCtlColors $1 111827 FFFFFF
    GetDlgItem $1 $0 1029
    SendMessage $1 ${WM_SETFONT} $FontSmall 0
    SetCtlColors $1 6B7280 transparent
FunctionEnd

Function un.ShowUnInstFiles
    Call un.LayoutInstFilesPage
    FindWindow $0 "#32770" "" $HWNDPARENT
    GetDlgItem $1 $0 1006
    System::Call 'user32::SendMessageW(i$1, i${WM_SETFONT}, i$FontStatus, i1)'
    SetCtlColors $1 111827 FFFFFF
    ; 卸载文件路径枚举详情列表（1016）同样比状态行再小一号
    GetDlgItem $1 $0 1016
    System::Call 'user32::SendMessageW(i$1, i${WM_SETFONT}, i$FontDetail, i1)'
FunctionEnd

Function PreWelcome
    ${If} $IsInstalled == "1"
        Abort
    ${EndIf}
FunctionEnd

; 卸载后重装：卸载阶段结束后恢复安装向导标题，避免安装页仍显示「卸载旧版」
Function PreInstFiles
    ${If} $InstallMode == "2"
        Abort
    ${EndIf}
    ${If} $InstallMode == "1"
        System::Call 'user32::SendMessageW(i$HWNDPARENT, i${WM_SETTEXT}, i0, w "BtUnlock ${APPVER} 安装向导")'
    ${EndIf}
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

    ${If} $InstalledVersion == "旧版"
        StrCpy $0 "旧版"
    ${Else}
        StrCpy $0 "v$InstalledVersion"
    ${EndIf}
    ; 页眉只保留品牌位图；标题与版本说明放在内容区顶部，与三行选项形成统一左对齐轴
    !insertmacro MUI_HEADER_TEXT "" ""

    nsDialogs::Create 1018
    Pop $ModeDialog
    ${If} $ModeDialog == error
        Abort
    ${EndIf}

    ; 本页使用小一档字体 + 更高的控件高度，保证高 DPI 下中文字形完整、行间不拥挤
    ${NSD_CreateLabel} 0 0u 100% 16u "选择操作"
    Pop $ModeTitle
    SendMessage $ModeTitle ${WM_SETFONT} $FontModeTitle 0
    SetCtlColors $ModeTitle 111827 transparent
    ${NSD_CreateLabel} 0 15u 100% 15u "已安装 BtUnlock $0，可升级至 v${APPVER}"
    Pop $ModeStatus
    SendMessage $ModeStatus ${WM_SETFONT} $FontModeSmall 0
    SetCtlColors $ModeStatus 6B7280 transparent

    ${NSD_CreateRadioButton} 0 32u 250u 17u "修复安装（推荐）"
    Pop $RadioRepair
    ${NSD_Check} $RadioRepair
    SendMessage $RadioRepair ${WM_SETFONT} $FontModeBody 0
    ${NSD_CreateLabel} 16u 47u 250u 16u "保留设备、密码与设置"
    Pop $HintRepair
    SendMessage $HintRepair ${WM_SETFONT} $FontModeSmall 0
    SetCtlColors $HintRepair 6B7280 transparent
    ${NSD_CreateBitmap} 282u 34u 16u 16u ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\opt-repair.bmp" $BmpHandle

    ${NSD_CreateRadioButton} 0 65u 250u 17u "卸载后重装"
    Pop $RadioClean
    SendMessage $RadioClean ${WM_SETFONT} $FontModeBody 0
    ${NSD_CreateLabel} 16u 80u 250u 16u "清除全部数据后安装新版"
    Pop $HintClean
    SendMessage $HintClean ${WM_SETFONT} $FontModeSmall 0
    SetCtlColors $HintClean 6B7280 transparent
    ${NSD_CreateBitmap} 282u 67u 16u 16u ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\opt-clean.bmp" $BmpHandle

    ${NSD_CreateRadioButton} 0 98u 250u 17u "仅卸载"
    Pop $RadioUninstall
    SendMessage $RadioUninstall ${WM_SETFONT} $FontModeBody 0
    ${NSD_CreateLabel} 16u 113u 250u 16u "移除程序与全部数据"
    Pop $HintUninstall
    SendMessage $HintUninstall ${WM_SETFONT} $FontModeSmall 0
    SetCtlColors $HintUninstall 6B7280 transparent
    ${NSD_CreateBitmap} 282u 100u 16u 16u ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\opt-uninstall.bmp" $BmpHandle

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

        ; 统一安装到标准目录；旧自定义目录由 CleanLegacyCustomDir 清理
    ${EndIf}
FunctionEnd

; 卸载后重装的独立卸载阶段：先给出明确的卸载说明，再同步清理旧程序与数据，最后才进入安装向导
Function PageCleanReinstall
    ${If} $InstallMode != "1"
        Abort
    ${EndIf}

    System::Call 'user32::SendMessageW(i$HWNDPARENT, i${WM_SETTEXT}, i0, w "BtUnlock ${APPVER} 卸载旧版")'
    !insertmacro MUI_HEADER_TEXT "卸载旧版" "随后安装 v${APPVER}"

    nsDialogs::Create 1018
    Pop $CleanDialog
    ${If} $CleanDialog == error
        Abort
    ${EndIf}

    ${If} $InstalledVersion == "旧版"
        StrCpy $0 "旧版"
    ${Else}
        StrCpy $0 "v$InstalledVersion"
    ${EndIf}
    ${NSD_CreateBitmap} 0 0 48 48 ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\icon-clean.bmp" $BmpHandle
    ${NSD_CreateLabel} 34u 0u 246u 18u "卸载 BtUnlock $0"
    Pop $CleanTitle
    SendMessage $CleanTitle ${WM_SETFONT} $FontModeTitle 0
    SetCtlColors $CleanTitle 111827 transparent
    ${NSD_CreateLabel} 34u 17u 246u 18u "清除旧版程序与数据"
    Pop $2
    SendMessage $2 ${WM_SETFONT} $FontModeSmall 0
    SetCtlColors $2 6B7280 transparent
    ${NSD_CreateLabel} 0 36u 100% 1 ""
    Pop $2
    SetCtlColors $2 FFFFFF E9EDF3

    ; 实时卸载进度区：字号与「选择操作」页一致；状态文字必须不透明底色，否则高频刷新会叠字
    ${NSD_CreateLabel} 0 46u 235u 18u "准备卸载…"
    Pop $CleanStepLabel
    SendMessage $CleanStepLabel ${WM_SETFONT} $FontModeBody 0
    SetCtlColors $CleanStepLabel 0369A1 FFFFFF
    ${NSD_CreateLabel} 240u 46u 60u 18u "0%"
    Pop $CleanPctLabel
    ${NSD_AddStyle} $CleanPctLabel ${SS_RIGHT}
    SendMessage $CleanPctLabel ${WM_SETFONT} $FontModeBody 0
    SetCtlColors $CleanPctLabel 0369A1 FFFFFF
    ${NSD_CreateProgressBar} 0 64u 100% 8u ""
    Pop $CleanProgress
    ${NSD_AddStyle} $CleanProgress 0x1 ; PBS_SMOOTH
    ${NSD_ProgressBar_SetRange32} $CleanProgress 0 100
    ${NSD_ProgressBar_SetPos} $CleanProgress 0
    ${NSD_CreateLabel} 0 76u 100% 18u "请稍候…"
    Pop $CleanHint
    SendMessage $CleanHint ${WM_SETFONT} $FontModeSmall 0
    SetCtlColors $CleanHint 6B7280 transparent
    nsDialogs::Show
FunctionEnd

Function PageCleanReinstallLeave
    ; 卸载期间锁定导航按钮（与原先同步执行时不可中断的行为一致），仅启用界面进度刷新
    StrCpy $CleanUiEnabled "1"
    GetDlgItem $0 $HWNDPARENT 1
    EnableWindow $0 0
    GetDlgItem $0 $HWNDPARENT 2
    EnableWindow $0 0
    GetDlgItem $0 $HWNDPARENT 3
    EnableWindow $0 0
    Call CleanExistingInstallation
    StrCpy $CleanUiEnabled "0"
    GetDlgItem $0 $HWNDPARENT 1
    EnableWindow $0 1
    GetDlgItem $0 $HWNDPARENT 2
    EnableWindow $0 1
    GetDlgItem $0 $HWNDPARENT 3
    EnableWindow $0 1
    MessageBox MB_OK|MB_ICONINFORMATION "旧版已清除，接下来安装 v${APPVER}。"
FunctionEnd

; 仅卸载：全程只显示卸载文案，完成后直接退出，不会出现任何安装页面
Function PageUninstallOnly
    ${If} $InstallMode != "2"
        Abort
    ${EndIf}

    System::Call 'user32::SendMessageW(i$HWNDPARENT, i${WM_SETTEXT}, i0, w "BtUnlock ${APPVER} 卸载向导")'
    !insertmacro MUI_HEADER_TEXT "卸载 BtUnlock" "移除程序与全部数据"

    nsDialogs::Create 1018
    Pop $CleanDialog
    ${If} $CleanDialog == error
        Abort
    ${EndIf}

    GetDlgItem $0 $HWNDPARENT 1
    System::Call 'user32::SendMessageW(i$0, i${WM_SETTEXT}, i0, w "卸载(U)")'
    ; 仅卸载页是单步动作，隐藏「上一步」，点击「卸载」后直接执行并退出
    GetDlgItem $0 $HWNDPARENT 3
    ShowWindow $0 ${SW_HIDE}

    ${If} $InstalledVersion == "旧版"
        StrCpy $0 "旧版"
    ${Else}
        StrCpy $0 "v$InstalledVersion"
    ${EndIf}
    ${NSD_CreateBitmap} 0 0 48 48 ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\icon-uninstall.bmp" $BmpHandle
    ${NSD_CreateLabel} 34u 0u 246u 18u "卸载 BtUnlock $0"
    Pop $CleanTitle
    SendMessage $CleanTitle ${WM_SETFONT} $FontModeTitle 0
    SetCtlColors $CleanTitle 111827 transparent
    ${NSD_CreateLabel} 34u 17u 246u 18u "移除程序、组件与全部数据"
    Pop $2
    SendMessage $2 ${WM_SETFONT} $FontModeSmall 0
    SetCtlColors $2 6B7280 transparent
    ${NSD_CreateLabel} 0 36u 100% 1 ""
    Pop $2
    SetCtlColors $2 FFFFFF E9EDF3

    ; 实时卸载进度区：与安装向导「选择操作」页同字体；红色语义色对应「移除 / 卸载」，
    ; 状态文字用不透明白底，避免高频刷新时旧字形擦不掉造成叠层
    ${NSD_CreateLabel} 0 46u 235u 18u "准备卸载…"
    Pop $CleanStepLabel
    SendMessage $CleanStepLabel ${WM_SETFONT} $FontModeBody 0
    SetCtlColors $CleanStepLabel DC2626 FFFFFF
    ${NSD_CreateLabel} 240u 46u 60u 18u "0%"
    Pop $CleanPctLabel
    ${NSD_AddStyle} $CleanPctLabel ${SS_RIGHT}
    SendMessage $CleanPctLabel ${WM_SETFONT} $FontModeBody 0
    SetCtlColors $CleanPctLabel DC2626 FFFFFF
    ${NSD_CreateProgressBar} 0 64u 100% 8u ""
    Pop $CleanProgress
    ${NSD_AddStyle} $CleanProgress 0x1 ; PBS_SMOOTH
    ${NSD_ProgressBar_SetRange32} $CleanProgress 0 100
    ${NSD_ProgressBar_SetPos} $CleanProgress 0
    ${NSD_CreateLabel} 0 76u 100% 18u "请稍候…"
    Pop $CleanHint
    SendMessage $CleanHint ${WM_SETFONT} $FontModeSmall 0
    SetCtlColors $CleanHint 6B7280 transparent
    nsDialogs::Show
FunctionEnd

Function PageUninstallOnlyLeave
    StrCpy $CleanUiEnabled "1"
    GetDlgItem $0 $HWNDPARENT 1
    EnableWindow $0 0
    GetDlgItem $0 $HWNDPARENT 2
    EnableWindow $0 0
    GetDlgItem $0 $HWNDPARENT 3
    EnableWindow $0 0
    Call CleanExistingInstallation
    StrCpy $CleanUiEnabled "0"
    GetDlgItem $0 $HWNDPARENT 1
    EnableWindow $0 1
    GetDlgItem $0 $HWNDPARENT 2
    EnableWindow $0 1
    GetDlgItem $0 $HWNDPARENT 3
    EnableWindow $0 1
    ; 完成后直接退出，不再弹「已卸载」确认框，点一次「卸载」即完成整个卸载流程
    Quit
FunctionEnd

; 同步清理旧安装与数据：全部在安装器内原生执行，不调用 NSIS 自拷贝卸载器，
; 避免后台复制体与新安装写入并发而把刚装好的文件/数据目录删掉
Function CleanExistingInstallation
    SetShellVarContext all
    SetRegView 64

    ; 仅更新进度条与状态文字，不改变下方任何清理命令及其执行顺序
    Push "停止后台进程…"
    Push 8
    Call CleanProgressStep

    ; 1. 先停 SYSTEM 后台任务与所有进程，再等待文件句柄释放
    nsExec::ExecToLog 'schtasks /End /TN "BtUnlockBootMonitor"'
    nsExec::ExecToLog 'schtasks /Delete /TN "BtUnlockBootMonitor" /F'
    nsExec::ExecToLog 'schtasks /Delete /TN "BtUnlockAutoStart" /F'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BtUnlock"
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BluetoothLockWindow"
    nsExec::Exec 'taskkill /F /IM BtUnlock.exe'
    nsExec::Exec 'taskkill /F /IM BtUnlockAgent.exe'
    System::Call 'kernel32::Sleep(i 600)'

    Push "移除锁屏组件…"
    Push 24
    Call CleanProgressStep

    ; 2. 调用旧客户端卸载例程：移除凭据提供程序、恢复锁屏壁纸、清除加密凭据与配置
    IfFileExists "$DetectedInstallDir\BtUnlock.exe" 0 skip_app_clean
        ExecWait '"$DetectedInstallDir\BtUnlock.exe" --uninstall --silent'
    skip_app_clean:

    Push "清理系统登记…"
    Push 48
    Call CleanProgressStep

    ; 3. 兜底清理 COM 与凭据提供程序注册表
    nsExec::ExecToLog 'reg delete "HKCR\CLSID\${CLSID}" /f'
    nsExec::ExecToLog 'reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\${CLSID}" /f'

    Push "清除数据与日志…"
    Push 64
    Call CleanProgressStep

    ; 4. 清理受保护数据目录（含客户端/代理/CP 日志）与快捷方式
    RMDir /r /REBOOTOK "$APPDATA\BtUnlock"
    Delete "$SMPROGRAMS\BtUnlock\BtUnlock.lnk"
    Delete "$SMPROGRAMS\BtUnlock\卸载 BtUnlock.lnk"
    RMDir "$SMPROGRAMS\BtUnlock"
    Delete "$DESKTOP\BtUnlock.lnk"

    Push "删除程序文件…"
    Push 84
    Call CleanProgressStep

    ; 5. 删除旧程序目录与登记信息，占用文件标记重启后删除以免阻断后续安装
    IfFileExists "$DetectedInstallDir\uninstall.exe" 0 clean_dir_files
        Delete /REBOOTOK "$DetectedInstallDir\uninstall.exe"
    clean_dir_files:
    RMDir /r /REBOOTOK "$DetectedInstallDir"
    DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock"
    DeleteRegKey HKLM "Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock"
    DeleteRegKey HKLM "Software\BtUnlock"
    DeleteRegKey HKLM "SOFTWARE\WOW6432Node\BtUnlock"
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, i 0, i 0)'

    Push "卸载完成"
    Push 100
    Call CleanProgressStep
FunctionEnd

; 旧自定义安装目录迁移：注销旧组件、删除旧目录与登记信息，统一收敛到标准目录
Function CleanLegacyCustomDir
    StrCmp $LegacyCustomDir "" legacy_done
    DetailPrint "正在清理旧自定义目录…"
    nsExec::Exec 'taskkill /F /IM BtUnlock.exe'
    nsExec::Exec 'taskkill /F /IM BtUnlockAgent.exe'
    IfFileExists "$LegacyCustomDir\BtUnlock.exe" 0 legacy_unreg
        ExecWait '"$LegacyCustomDir\BtUnlock.exe" --uninstall --silent'
    legacy_unreg:
    nsExec::ExecToLog 'reg delete "HKCR\CLSID\${CLSID}" /f'
    nsExec::ExecToLog 'reg delete "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\${CLSID}" /f'
    Delete /REBOOTOK "$LegacyCustomDir\uninstall.exe"
    RMDir /r /REBOOTOK "$LegacyCustomDir"
    StrCpy $LegacyCustomDir ""
legacy_done:
FunctionEnd

Section "安装 BtUnlock" SecMain
    SectionIn RO
    SetShellVarContext all

    ; 0. 仅卸载与卸载后重装的清理都已在自定义页面同步完成，这里兜底防止误执行安装
    StrCmp $InstallMode "2" 0 skip_uninstall_only
        Abort
    skip_uninstall_only:

    ; 状态行（1006）用不透明背景重绘后逐文件进度清晰可见；
    ; 同时用 DetailPrint 输出中文步骤到详情列表，二者同时展示
    SetDetailsPrint both

    ; 1. 停止可能残留的旧实例与后台代理任务，并清理旧自定义安装目录
    DetailPrint "正在停止旧实例…"
    nsExec::Exec 'schtasks /End /TN "BtUnlockBootMonitor"'
    nsExec::Exec 'taskkill /F /IM BtUnlock.exe'
    nsExec::Exec 'taskkill /F /IM BtUnlockAgent.exe'
    Call CleanLegacyCustomDir

    ; 2. 取消旧版客户端开机自启（解锁由后台监控完成，客户端不再自启）
    nsExec::Exec 'schtasks /Delete /TN "BtUnlockAutoStart" /F'
    DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "BtUnlock"

    ; 3. 升级清理：删除旧版自带的 .NET 运行时与遗留 DLL，保留 %ProgramData%\BtUnlock 中的配置和授权设备
    DetailPrint "正在清理旧版程序文件…"
    Call RemoveStaleProgramFiles

    ; 4. 复制框架依赖发布产物（需系统已安装 64 位 .NET 10 桌面运行时）
    DetailPrint "正在复制程序文件…"
    SetOutPath "$INSTDIR"
    File /r "${STAGE}\*.*"

    ; 4. 凭据提供程序注册 + 保持系统默认锁屏壁纸（调用客户端内置安装例程，静默执行）
    DetailPrint "正在安装锁屏解锁…"
    ExecWait '"$INSTDIR\BtUnlock.exe" --install --silent' $0
    StrCmp $0 "0" 0 install_failed

    ; 5. 数据目录与权限：仅 SYSTEM 与 Administrators，禁用继承、清除旧 ACL，所有者 Administrators
    ; --install --silent 会启动后台代理，代理通过 presence.bin.tmp -> presence.bin 原子替换写状态。
    ; icacls /T 递归遍历遇到被占用/删除挂起的状态文件会稳定报「句柄无效」(退出码 6)，
    ; 因此改用客户端内置 SecureAcl（与密码保存闸门同源，启用 SeTakeOwnership/SeRestorePrivilege，
    ; 并对可重建的瞬态状态文件做删除/跳过处理），收紧后回读核验；失败立即中止（fail-closed）。
    ; 步骤 6 会重新创建并启动后台任务。
    DetailPrint "正在暂停后台服务以收紧数据目录权限…"
    nsExec::Exec 'schtasks /End /TN "BtUnlockBootMonitor"'
    nsExec::Exec 'taskkill /F /IM BtUnlockAgent.exe'
    Sleep 500

    DetailPrint "正在收紧数据目录权限…"
    CreateDirectory "$APPDATA\BtUnlock"
    ExecWait '"$INSTDIR\BtUnlock.exe" --protect-data-dir --silent' $0
    Push "protect-data-dir rc=$0"
    Call FileWriteSetupLog
    StrCmp $0 "0" 0 acl_failed
    Goto acl_done
install_failed:
    DetailPrint "锁屏解锁组件安装失败（详见安装日志）"
    MessageBox MB_OK|MB_ICONSTOP "锁屏解锁组件没有装好，本次安装已中止。$\r$\n请以管理员身份重新运行安装包，或先修复系统后重试。"
    Abort
acl_failed:
    DetailPrint "程序数据保护设置失败（详见安装日志）"
    MessageBox MB_OK|MB_ICONSTOP "这台电脑的安全设置阻止了安装，本次安装已中止。$\r$\n请以管理员身份重新运行安装包后重试。"
    Abort
acl_done:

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
    DetailPrint "正在创建快捷方式…"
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
    nsExec::Exec 'taskkill /F /IM BtUnlock.exe'
    nsExec::Exec 'taskkill /F /IM BtUnlockAgent.exe'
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

    ; 4. 删除受保护数据目录（含日志）、快捷方式与程序文件
    RMDir /r /REBOOTOK "$APPDATA\BtUnlock"
    Delete "$SMPROGRAMS\BtUnlock\BtUnlock.lnk"
    Delete "$SMPROGRAMS\BtUnlock\卸载 BtUnlock.lnk"
    RMDir "$SMPROGRAMS\BtUnlock"
    Delete "$DESKTOP\BtUnlock.lnk"
    ; 刷新 Shell 图标缓存，避免卸载后桌面 / 任务栏残留已失效图标
    System::Call 'shell32::SHChangeNotify(i 0x08000000, i 0, i 0, i 0)'

    RMDir /r /REBOOTOK "$INSTDIR"

    DeleteRegKey HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock"
    DeleteRegKey HKLM "Software\BtUnlock"
SectionEnd
