using BtUnlock.Core;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>
/// 桌面状态卡片、托盘图标与托盘菜单的共享状态快照。
/// 统一就绪判定、状态分级与文案口径，杜绝三处独立推断导致的偶发不同步。
/// </summary>
public sealed record StatusSnapshot(
    StatusLevel Level,
    bool RadioOff,
    bool Paused,
    bool Alert,
    bool Ready,
    bool NeedsSetup,
    bool Departing,
    bool Reconnecting,
    bool Present,
    bool WorkstationLocked,
    string StateBrushKey,
    string IconBrushKey,
    string MainTitleText,
    string TrayText);

/// <summary>系统状态唯一解析入口：桌面=可锁定，锁屏/登录界面=可解锁。</summary>
public static class SystemStatus
{
    public static StatusSnapshot Resolve(BluetoothMonitor monitor, int authCount, InstallState? install = null)
    {
        install ??= InstallationService.GetInstallStateCached();
        bool credOk = CredentialService.HasCredential;
        bool radioOff = !monitor.RadioAvailable;
        bool paused = monitor.Paused;
        bool ready = install.CpRegistered && install.BackgroundActive && credOk && authCount > 0;
        bool departing = monitor.UiDepartureWarning;
        bool reconnecting = monitor.UiReconnecting;
        bool present = monitor.State == PresenceState.Present;
        bool alert = paused || radioOff;
        bool needsSetup = !alert && !ready;
        bool locked = monitor.IsWorkstationLocked;
        var level = StatusPresentation.LevelOf(!radioOff, paused, ready, departing, reconnecting, present);

        // 与 App.xaml 静态四色一一对应：绿/蓝/琥珀/红
        string iconKey = level switch
        {
            StatusLevel.Ok => "IconOk",
            StatusLevel.Paused => "IconPaused",
            StatusLevel.Error => "IconError",
            _ => "IconInfo"
        };
        string stateKey = level switch
        {
            StatusLevel.Ok => "StateOk",
            StatusLevel.Paused => "StateWarn",
            StatusLevel.Error => "StateError",
            _ => "StateInfo"
        };

        string deviceKey = radioOff ? "status_alert_radio"
            : paused ? "status_alert_paused"
            : departing ? "status_departing"
            : reconnecting ? "status_reconnecting"
            : present ? (ready ? "status_present" : "status_present_device")
            : authCount == 0 ? "status_no_auth"
            : (ready ? "status_absent" : "status_absent_device");
        // 自动解锁尚未就绪时保留「设备连接状态 + 请完成设置激活功能」的层级，
        // 具体缺项仍在下方设置清单逐行展示，状态卡片不重复列举。
        string mainTitle = needsSetup
            ? L.Fmt("status_activate_setup", L.Get(deviceKey))
            : L.Get(deviceKey);

        // 「可解锁」只在锁屏 / 登录界面生效；托盘常驻桌面，始终显示「可锁定」。
        string trayText = level switch
        {
            StatusLevel.Ok => L.Get(StatusPresentation.IsUnlockableContext(locked)
                ? "status_present_unlockable" : "status_present"),
            StatusLevel.Paused => L.Get(departing ? "status_departing" : "status_paused_alert"),
            StatusLevel.Error => L.Get(radioOff ? "status_radio_off" : "ready_no"),
            _ => L.Get(reconnecting ? "status_reconnecting" : "status_absent")
        };

        return new StatusSnapshot(level, radioOff, paused, alert, ready, needsSetup,
            departing, reconnecting, present, locked, stateKey, iconKey, mainTitle, trayText);
    }
}
