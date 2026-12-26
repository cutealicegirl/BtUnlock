using BtUnlock.Core;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>
/// 桌面状态卡片、托盘图标与托盘菜单的共享状态快照。
/// 统一四态判定、状态分级与文案口径，杜绝三处独立推断导致的偶发不同步。
/// </summary>
public sealed record StatusSnapshot(
    StatusLevel Level,
    SystemState State,
    bool RadioOff,
    bool Paused,
    bool Alert,
    bool Ready,
    bool NeedsSetup,
    bool Departing,
    bool Reconnecting,
    bool Present,
    bool WorkstationLocked,
    bool LockScreenUnlockable,
    string StateBrushKey,
    string IconBrushKey,
    string MainTitleText,
    string DetailText,
    string TrayText);

/// <summary>
/// 系统状态唯一解析入口：
/// 已解锁（桌面）= 当前可锁定 / 不可锁定；已锁定（锁屏 / 登录界面）= 当前可解锁 / 不可解锁。
/// </summary>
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
        bool lockScreenUnlockable = monitor.LockScreenUnlockable;
        bool desktopLockable = StatusPresentation.IsDesktopLockable(
            !radioOff, paused, ready, present, departing, reconnecting);
        var state = StatusPresentation.StateOf(locked, desktopLockable, lockScreenUnlockable);
        // 锁屏侧「在场」以代理权威可解锁状态为准；桌面侧沿用设备在场 + 离场预警的四级优先级
        var level = StatusPresentation.LevelOf(!radioOff, paused, ready,
            locked ? false : departing, reconnecting, locked ? lockScreenUnlockable : present);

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

        // 主标题固定为四态之一；具体设备连接状态与缺项另起一行，不与主标题抢层级
        string title = L.Get(StatusPresentation.TitleKeyFor(state));
        string deviceKey = radioOff ? "status_alert_radio"
            : paused ? "status_alert_paused"
            : departing && !locked ? "status_departing"
            : reconnecting ? "status_reconnecting"
            : locked
                ? (lockScreenUnlockable ? "status_present_unlockable"
                    : present ? "status_present_not_ready" : "status_absent_unlock")
            : present ? (ready ? "status_present" : "status_present_device")
            : authCount == 0 ? "status_no_auth"
            : (ready ? "status_absent" : "status_absent_device");
        // 自动解锁尚未就绪时保留「设备连接状态 + 请完成设置激活功能」的层级，
        // 具体缺项仍在下方设置清单逐行展示，状态卡片不重复列举。
        string detail = needsSetup ? L.Fmt("status_activate_setup", L.Get(deviceKey)) : L.Get(deviceKey);

        return new StatusSnapshot(level, state, radioOff, paused, alert, ready, needsSetup,
            departing, reconnecting, present, locked, lockScreenUnlockable,
            stateKey, iconKey, title, detail, title);
    }
}
