Unicode true

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "nsDialogs.nsh"

!define APPNAME "BtUnlock"
!define APPVER "4.0.1"
!define PUBLISHER "BtUnlock"
!define STAGE "..\dist\stage"
!define CLSID "{7E6F3A41-9C2B-4D8E-B1A5-2F0C8D4E7A19}"
!define PROJECT_URL "https://github.com/cutealicegirl/BtUnlock"

Name "BtUnlock ${APPVER}"
; 安装程序窗口兼用于维护（修复 / 重装 / 卸载），标题不写死「安装」以免卸载流程出现安装文案；
; 各模式的窗口标题在 .onGUIInit / un.onGUIInit 与自定义页面中按实际流程动态设置
Caption "BtUnlock ${APPVER}"
OutFile "..\dist\BtUnlock-Setup-${APPVER}.exe"
InstallDir "$PROGRAMFILES64\BtUnlock"
InstallDirRegKey HKLM "Software\BtUnlock" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma

VIProductVersion "4.0.1.0"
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
!define MUI_WELCOMEPAGE_TEXT "已配对蓝牙设备靠近时解锁，离开时自动锁屏。$\r$\n仅用于个人电脑，请勿用于生产或高安全环境。"
!define MUI_FINISHPAGE_TITLE "安装完成"
!define MUI_FINISHPAGE_TEXT "已安装 BtUnlock v${APPVER}，后台监控已启动。$\r$\n打开主程序即可授权设备并设置密码。"
!define MUI_FINISHPAGE_LINK "GitHub 项目主页"
!define MUI_FINISHPAGE_LINK_LOCATION "${PROJECT_URL}"

Var /GLOBAL IsInstalled
Var /GLOBAL InstalledVersion
Var /GLOBAL DetectedInstallDir
Var /GLOBAL InstallMode
Var /GLOBAL ModeDialog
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
Var /GLOBAL FontBold
Var /GLOBAL UiDpi

; 首次安装：欢迎页 → 安装；已安装：维护方式页 → 按选择进入清理/卸载或安装，绝不混用文案
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreWelcome
!insertmacro MUI_PAGE_WELCOME
Page custom PageInstallMode PageInstallModeLeave
Page custom PageCleanReinstall PageCleanReinstallLeave
Page custom PageUninstallOnly PageUninstallOnlyLeave
!define MUI_PAGE_CUSTOMFUNCTION_PRE PreDirectory
!insertmacro MUI_PAGE_DIRECTORY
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

Function un.onInit
    System::Call 'user32::SetProcessDPIAware()'
FunctionEnd

; 仅界面美化：按实际 DPI 缩放字体，统一字号，隐藏 NSIS 默认水印
Function InitInstallerUi
    System::Call 'user32::GetDC(i0)i.r1'
    System::Call 'gdi32::GetDeviceCaps(i$1, i88)i.r0'
    System::Call 'user32::ReleaseDC(i0, i$1)'
    StrCpy $UiDpi $0
    IntOp $0 11 * $UiDpi
    IntOp $0 $0 / 96
    CreateFont $FontTitle "Microsoft YaHei UI" $0 700
    IntOp $0 9 * $UiDpi
    IntOp $0 $0 / 96
    CreateFont $FontBody  "Microsoft YaHei UI" $0 400
    IntOp $0 8 * $UiDpi
    IntOp $0 $0 / 96
    CreateFont $FontSmall "Microsoft YaHei UI" $0 400
    IntOp $0 9 * $UiDpi
    IntOp $0 $0 / 96
    CreateFont $FontBold  "Microsoft YaHei UI" $0 700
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
    IntOp $0 11 * $UiDpi
    IntOp $0 $0 / 96
    CreateFont $FontTitle "Microsoft YaHei UI" $0 700
    IntOp $0 9 * $UiDpi
    IntOp $0 $0 / 96
    CreateFont $FontBody  "Microsoft YaHei UI" $0 400
    IntOp $0 8 * $UiDpi
    IntOp $0 $0 / 96
    CreateFont $FontSmall "Microsoft YaHei UI" $0 400
    IntOp $0 9 * $UiDpi
    IntOp $0 $0 / 96
    CreateFont $FontBold  "Microsoft YaHei UI" $0 700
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
    Call InitInstallerUi
    ; 窗口标题只写当前流程名称，不把「卸载」误标成「安装」
    ${If} $IsInstalled == "1"
        SendMessage $HWNDPARENT ${WM_SETTEXT} 0 "STR:BtUnlock ${APPVER} 维护向导"
    ${Else}
        SendMessage $HWNDPARENT ${WM_SETTEXT} 0 "STR:BtUnlock ${APPVER} 安装向导"
    ${EndIf}
FunctionEnd

Function un.GuiInit
    Call un.InitInstallerUi
    SendMessage $HWNDPARENT ${WM_SETTEXT} 0 "STR:BtUnlock ${APPVER} 卸载向导"
FunctionEnd

; 长步骤期间分派 Windows 消息，让进度条与状态文字实时刷新（不改变任何业务步骤）
Function UiPump
    ${If} $CleanUiEnabled != "1"
        Return
    ${EndIf}
    Push $0
    ${If} $CleanProgress != ""
        System::Call 'user32::InvalidateRect(i$CleanProgress, i0, i1)'
    ${EndIf}
    ${If} $CleanStepLabel != ""
        System::Call 'user32::InvalidateRect(i$CleanStepLabel, i0, i1)'
    ${EndIf}
    ${If} $CleanPctLabel != ""
        System::Call 'user32::InvalidateRect(i$CleanPctLabel, i0, i1)'
    ${EndIf}
    System::Call 'user32::PeekMessage(i$MsgBuf, i0, i0, i0, i1)i.r0'
ui_pump_loop:
    ${If} $0 != 0
        System::Call 'user32::TranslateMessage(i$MsgBuf)'
        System::Call 'user32::DispatchMessage(i$MsgBuf)'
        System::Call 'user32::PeekMessage(i$MsgBuf, i0, i0, i0, i1)i.r0'
        Goto ui_pump_loop
    ${EndIf}
    ${If} $CleanDialog != ""
        System::Call 'user32::UpdateWindow(i$CleanDialog)'
    ${EndIf}
    Pop $0
FunctionEnd

; 入栈顺序：先状态文字，后进度百分比
Function CleanProgressStep
    Pop $0
    Pop $1
    ${If} $CleanUiEnabled == "1"
        ${If} $CleanStepLabel != ""
            ${NSD_SetText} $CleanStepLabel "$1"
        ${EndIf}
        ${If} $CleanPctLabel != ""
            ${NSD_SetText} $CleanPctLabel "$0%"
        ${EndIf}
        ${If} $CleanProgress != ""
            ${NSD_ProgressBar_SetPos} $CleanProgress $0
        ${EndIf}
        Call UiPump
    ${EndIf}
FunctionEnd

Function ShowInstFiles
    FindWindow $0 "#32770" "" $HWNDPARENT
    GetDlgItem $1 $0 1006
    SendMessage $1 ${WM_SETFONT} $FontBold 0
    SetCtlColors $1 059669 transparent
    GetDlgItem $1 $0 1016
    SendMessage $1 ${WM_SETFONT} $FontBody 0
FunctionEnd

Function un.ShowUnConfirm
    FindWindow $0 "#32770" "" $HWNDPARENT
    GetDlgItem $1 $0 1006
    SendMessage $1 ${WM_SETFONT} $FontBody 0
    SetCtlColors $1 111827 transparent
    GetDlgItem $1 $0 1029
    SendMessage $1 ${WM_SETFONT} $FontSmall 0
    SetCtlColors $1 6B7280 transparent
FunctionEnd

Function un.ShowUnInstFiles
    FindWindow $0 "#32770" "" $HWNDPARENT
    GetDlgItem $1 $0 1006
    SendMessage $1 ${WM_SETFONT} $FontBold 0
    SetCtlColors $1 DC2626 transparent
    GetDlgItem $1 $0 1016
    SendMessage $1 ${WM_SETFONT} $FontBody 0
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
    ; 仅卸载模式不出现任何安装页面（正常流程已在自定义卸载页退出，此处兜底）
    ${If} $InstallMode == "2"
        Abort
    ${EndIf}
    ; 卸载后重装：卸载阶段结束后恢复安装向导标题，避免安装页仍显示「卸载旧版」
    ${If} $InstallMode == "1"
        SendMessage $HWNDPARENT ${WM_SETTEXT} 0 "STR:BtUnlock ${APPVER} 安装向导"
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

    ${If} $InstalledVersion == "旧版"
        StrCpy $0 "旧版"
    ${Else}
        StrCpy $0 "v$InstalledVersion"
    ${EndIf}
    !insertmacro MUI_HEADER_TEXT "选择操作" "BtUnlock $0 → v${APPVER}"

    nsDialogs::Create 1018
    Pop $ModeDialog
    ${If} $ModeDialog == error
        Abort
    ${EndIf}

    ; 顶部信息行
    ${NSD_CreateBitmap} 0 0 48 48 ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\icon-mode.bmp" $BmpHandle
    ${NSD_CreateLabel} 34u 2u 246u 11u "BtUnlock $0"
    Pop $ModeStatus
    SendMessage $ModeStatus ${WM_SETFONT} $FontBold 0
    SetCtlColors $ModeStatus 111827 transparent
    ${NSD_CreateLabel} 34u 15u 246u 11u "升级至 v${APPVER}"
    Pop $2
    SendMessage $2 ${WM_SETFONT} $FontSmall 0
    SetCtlColors $2 6B7280 transparent
    ${NSD_CreateLabel} 0 36u 100% 1 ""
    Pop $2
    SetCtlColors $2 FFFFFF E9EDF3

    ${NSD_CreateRadioButton} 0 42u 250u 11u "修复安装（推荐）"
    Pop $RadioRepair
    ${NSD_Check} $RadioRepair
    SendMessage $RadioRepair ${WM_SETFONT} $FontBody 0
    ${NSD_CreateLabel} 16u 53u 250u 10u "保留设备、密码与设置"
    Pop $HintRepair
    SendMessage $HintRepair ${WM_SETFONT} $FontSmall 0
    SetCtlColors $HintRepair 6B7280 transparent
    ${NSD_CreateBitmap} 282u 42u 24 24 ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\opt-repair.bmp" $BmpHandle

    ${NSD_CreateRadioButton} 0 68u 250u 11u "卸载后重装"
    Pop $RadioClean
    SendMessage $RadioClean ${WM_SETFONT} $FontBody 0
    ${NSD_CreateLabel} 16u 79u 250u 10u "清除全部数据后安装新版"
    Pop $HintClean
    SendMessage $HintClean ${WM_SETFONT} $FontSmall 0
    SetCtlColors $HintClean 6B7280 transparent
    ${NSD_CreateBitmap} 282u 68u 24 24 ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\opt-clean.bmp" $BmpHandle

    ${NSD_CreateRadioButton} 0 94u 250u 11u "仅卸载"
    Pop $RadioUninstall
    SendMessage $RadioUninstall ${WM_SETFONT} $FontBody 0
    ${NSD_CreateLabel} 16u 105u 250u 10u "移除程序与全部数据"
    Pop $HintUninstall
    SendMessage $HintUninstall ${WM_SETFONT} $FontSmall 0
    SetCtlColors $HintUninstall 6B7280 transparent
    ${NSD_CreateBitmap} 282u 94u 24 24 ""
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

        ; 修复与卸载后重装均默认覆盖原安装目录，避免用户误选造成双份安装
        ${If} $InstallMode != "2"
            StrCpy $INSTDIR "$DetectedInstallDir"
        ${EndIf}
    ${EndIf}
FunctionEnd

; 卸载后重装的独立卸载阶段：先给出明确的卸载说明，再同步清理旧程序与数据，最后才进入安装向导
Function PageCleanReinstall
    ${If} $InstallMode != "1"
        Abort
    ${EndIf}

    SendMessage $HWNDPARENT ${WM_SETTEXT} 0 "STR:BtUnlock ${APPVER} 卸载旧版"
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
    ${NSD_CreateLabel} 34u 2u 246u 11u "卸载 BtUnlock $0"
    Pop $CleanTitle
    SendMessage $CleanTitle ${WM_SETFONT} $FontBold 0
    SetCtlColors $CleanTitle 111827 transparent
    ${NSD_CreateLabel} 34u 15u 246u 11u "清除旧版程序与数据"
    Pop $2
    SendMessage $2 ${WM_SETFONT} $FontSmall 0
    SetCtlColors $2 6B7280 transparent
    ${NSD_CreateLabel} 0 36u 100% 1 ""
    Pop $2
    SetCtlColors $2 FFFFFF E9EDF3

    ; 实时卸载进度区
    ${NSD_CreateLabel} 0 48u 235u 11u "准备卸载…"
    Pop $CleanStepLabel
    SendMessage $CleanStepLabel ${WM_SETFONT} $FontBold 0
    SetCtlColors $CleanStepLabel 0369A1 transparent
    ${NSD_CreateLabel} 240u 48u 60u 11u "0%"
    Pop $CleanPctLabel
    ${NSD_AddStyle} $CleanPctLabel ${SS_RIGHT}
    SendMessage $CleanPctLabel ${WM_SETFONT} $FontBold 0
    SetCtlColors $CleanPctLabel 0369A1 transparent
    ${NSD_CreateProgressBar} 0 62u 100% 12u ""
    Pop $CleanProgress
    ${NSD_AddStyle} $CleanProgress 0x1 ; PBS_SMOOTH
    ${NSD_ProgressBar_SetRange32} $CleanProgress 0 100
    ${NSD_ProgressBar_SetPos} $CleanProgress 0
    ${NSD_CreateLabel} 0 78u 100% 10u "请稍候…"
    Pop $CleanHint
    SendMessage $CleanHint ${WM_SETFONT} $FontSmall 0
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

    SendMessage $HWNDPARENT ${WM_SETTEXT} 0 "STR:BtUnlock ${APPVER} 卸载向导"
    !insertmacro MUI_HEADER_TEXT "卸载 BtUnlock" "移除程序与全部数据"

    nsDialogs::Create 1018
    Pop $CleanDialog
    ${If} $CleanDialog == error
        Abort
    ${EndIf}

    GetDlgItem $0 $HWNDPARENT 1
    SendMessage $0 ${WM_SETTEXT} 0 "STR:卸载(U)"

    ${If} $InstalledVersion == "旧版"
        StrCpy $0 "旧版"
    ${Else}
        StrCpy $0 "v$InstalledVersion"
    ${EndIf}
    ${NSD_CreateBitmap} 0 0 48 48 ""
    Pop $1
    ${NSD_SetBitmap} $1 "$PLUGINSDIR\icon-uninstall.bmp" $BmpHandle
    ${NSD_CreateLabel} 34u 2u 246u 11u "卸载 BtUnlock $0"
    Pop $CleanTitle
    SendMessage $CleanTitle ${WM_SETFONT} $FontBold 0
    SetCtlColors $CleanTitle 111827 transparent
    ${NSD_CreateLabel} 34u 15u 246u 11u "移除程序、组件与全部数据"
    Pop $2
    SendMessage $2 ${WM_SETFONT} $FontSmall 0
    SetCtlColors $2 6B7280 transparent
    ${NSD_CreateLabel} 0 36u 100% 1 ""
    Pop $2
    SetCtlColors $2 FFFFFF E9EDF3

    ; 实时卸载进度区：红色语义色对应「移除 / 卸载」
    ${NSD_CreateLabel} 0 48u 235u 11u "准备卸载…"
    Pop $CleanStepLabel
    SendMessage $CleanStepLabel ${WM_SETFONT} $FontBold 0
    SetCtlColors $CleanStepLabel DC2626 transparent
    ${NSD_CreateLabel} 240u 48u 60u 11u "0%"
    Pop $CleanPctLabel
    ${NSD_AddStyle} $CleanPctLabel ${SS_RIGHT}
    SendMessage $CleanPctLabel ${WM_SETFONT} $FontBold 0
    SetCtlColors $CleanPctLabel DC2626 transparent
    ${NSD_CreateProgressBar} 0 62u 100% 12u ""
    Pop $CleanProgress
    ${NSD_AddStyle} $CleanProgress 0x1 ; PBS_SMOOTH
    ${NSD_ProgressBar_SetRange32} $CleanProgress 0 100
    ${NSD_ProgressBar_SetPos} $CleanProgress 0
    ${NSD_CreateLabel} 0 78u 100% 10u "请稍候…"
    Pop $CleanHint
    SendMessage $CleanHint ${WM_SETFONT} $FontSmall 0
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
    MessageBox MB_OK|MB_ICONINFORMATION "BtUnlock v${APPVER} 已卸载。"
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

    ; 4. 清理数据、日志、快捷方式
    RMDir /r /REBOOTOK "$APPDATA\BtUnlock"
    Delete "C:\Users\Public\btunlock-cp.log"
    Delete "C:\Users\Public\btunlock-boot.log"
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

Section "安装 BtUnlock" SecMain
    SectionIn RO
    SetShellVarContext all

    ; 0. 仅卸载与卸载后重装的清理都已在自定义页面同步完成，这里兜底防止误执行安装
    StrCmp $InstallMode "2" 0 skip_uninstall_only
        Abort
    skip_uninstall_only:

    ; 1. 停止可能残留的旧实例
    nsExec::Exec 'taskkill /F /IM BtUnlock.exe'
    nsExec::Exec 'taskkill /F /IM BtUnlockAgent.exe'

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

    ; 4. 删除数据、日志、快捷方式与程序文件
    RMDir /r /REBOOTOK "$APPDATA\BtUnlock"
    Delete "C:\Users\Public\btunlock-cp.log"
    Delete "C:\Users\Public\btunlock-boot.log"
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
