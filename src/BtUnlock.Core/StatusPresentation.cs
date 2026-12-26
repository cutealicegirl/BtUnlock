namespace BtUnlock.Core;

/// <summary>
/// 统一状态分级：托盘图标、托盘菜单圆点、桌面状态卡片共用同一套优先级与配色，
/// 避免各处独立推断造成状态颜色偶发不同步。
/// </summary>
public enum StatusLevel
{
    /// <summary>绿色：设备在场且功能就绪（桌面=可锁定，锁屏=可解锁）。</summary>
    Ok,
    /// <summary>蓝色：检测中 / 设备不在场（电脑已保护）/ 重连确认。</summary>
    Info,
    /// <summary>琥珀色：检测暂停 / 设备离场即将自动锁屏。</summary>
    Paused,
    /// <summary>红色：电脑蓝牙关闭 / 功能未就绪（缺凭据、缺授权设备、缺组件）。</summary>
    Error
}

/// <summary>
/// 系统的四种主状态：桌面（已解锁）可锁定 / 不可锁定，锁屏（已锁定）可解锁 / 不可解锁。
/// </summary>
public enum SystemState
{
    /// <summary>已解锁（桌面）· 当前可锁定：授权设备在场且功能就绪，离开即可自动锁屏。</summary>
    DesktopLockable,
    /// <summary>已解锁（桌面）· 当前不可锁定：设备不在场、未就绪、检测暂停或蓝牙关闭。</summary>
    DesktopNotLockable,
    /// <summary>已锁定（锁屏 / 登录界面）· 当前可解锁：CP 放行条件已满足，可提交解锁。</summary>
    LockScreenUnlockable,
    /// <summary>已锁定（锁屏 / 登录界面）· 当前不可解锁：仍在等待授权设备或功能未就绪。</summary>
    LockScreenNotUnlockable
}

/// <summary>
/// 状态语义：「可解锁」只在锁屏 / 登录界面生效；桌面侧统一是「可锁定」。
/// </summary>
public static class StatusPresentation
{
    /// <summary>唯一的状态分级入口，优先级：蓝牙关闭 &gt; 检测暂停 &gt; 未就绪 &gt; 离场预警 &gt; 重连 &gt; 在场/不在场。</summary>
    public static StatusLevel LevelOf(
        bool radioAvailable, bool paused, bool ready,
        bool departing, bool reconnecting, bool present)
    {
        if (!radioAvailable) return StatusLevel.Error;
        if (paused) return StatusLevel.Paused;
        if (!ready) return StatusLevel.Error;
        if (departing) return StatusLevel.Paused;
        if (reconnecting) return StatusLevel.Info;
        return present ? StatusLevel.Ok : StatusLevel.Info;
    }

    /// <summary>只有锁屏 / 登录界面才存在「可解锁」语境；桌面永远是「可锁定」语境。</summary>
    public static bool IsUnlockableContext(bool workstationLocked) => workstationLocked;

    /// <summary>桌面且功能就绪、授权设备在场：手机离开时即可自动锁屏，即「可锁定」。</summary>
    public static bool IsLockableOnDesktop(bool workstationLocked, bool ready, bool present) =>
        !workstationLocked && ready && present;

    /// <summary>识别耗时原子过程只允许存在于锁屏 / 登录界面，且检测未被暂停、蓝牙可用。</summary>
    public static bool IsDetectionCycleAllowed(bool lockScreenContext, bool paused, bool radioAvailable) =>
        lockScreenContext && !paused && radioAvailable;

    /// <summary>桌面「当前可锁定」：蓝牙可用、检测开启、功能就绪、授权设备在场且无离场/重连异常。</summary>
    public static bool IsDesktopLockable(
        bool radioAvailable, bool paused, bool ready, bool present, bool departing, bool reconnecting) =>
        radioAvailable && !paused && ready && present && !departing && !reconnecting;

    /// <summary>四种主状态的唯一解析入口：先按是否已锁定二分，再按可锁定 / 可解锁判定。</summary>
    public static SystemState StateOf(bool workstationLocked, bool desktopLockable, bool lockScreenUnlockable) =>
        workstationLocked
            ? (lockScreenUnlockable ? SystemState.LockScreenUnlockable : SystemState.LockScreenNotUnlockable)
            : (desktopLockable ? SystemState.DesktopLockable : SystemState.DesktopNotLockable);

    /// <summary>四态对应的主文案键：桌面=可锁定/不可锁定，锁屏=可解锁/不可解锁。</summary>
    public static string TitleKeyFor(SystemState state) => state switch
    {
        SystemState.DesktopLockable => "sys_desktop_lockable",
        SystemState.DesktopNotLockable => "sys_desktop_not_lockable",
        SystemState.LockScreenUnlockable => "sys_lockscreen_unlockable",
        _ => "sys_lockscreen_not_unlockable"
    };
}
