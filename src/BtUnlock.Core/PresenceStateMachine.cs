using System;
using System.Collections.Generic;
using System.Linq;

namespace BtUnlock.Core;

/// <summary>在场状态（纯数据，不依赖 WPF、Win32 或文件系统）。</summary>
public enum PresenceState
{
    Unknown,
    Absent,
    Present
}

/// <summary>单台授权设备在本轮检测中的一手观测数据；时间均由调用方注入。</summary>
public sealed record DeviceObservation(
    string Key,                 // 12 位大写十六进制 MAC
    bool Authorized,            // 是否在 config.json 的授权列表中
    bool Paired,                // 本机 Windows 蓝牙实测配对状态
    bool ConfigPaired,          // config.json 中记录的历史配对状态（仅兼容旧模式）
    bool Connected,             // 本机 Win32 实测当前 ACL 链路连通
    int Rssi,
    DateTime LastSeen,          // 真实一手信号（广播 / 有效 RSSI / 实测连接）时间
    DateTime? BleSeen,          // BLE 广播时间（只触发复检，不单独证明在场）
    int BleRssi,
    DateTime? PokeOkAt,         // SDP 探测成功时间（缓存型信息）
    DateTime? LastConnectedAt   // 最近一次实测链路连通时间
);

public sealed record PresencePolicy(
    bool Enabled,
    bool Paused,
    bool AutoUnlock,
    bool AutoLock,
    bool RadioAvailable,
    bool RequireConnectedLink,
    bool StrictPairedOnly,
    int UnlockRssiThreshold,
    int LockRssiThreshold,
    int FreshEvidenceWindowSec,
    int LinkGraceSec,
    int PokeFreshSec,
    int PresentConfirmCount,
    int AbsentConfirmCount,
    int LockGraceSec,
    int SignalLossTimeoutSec,
    int AutoLockCooldownSec,
    int ReconnectRetryCount,
    int ReconnectRetryIntervalSec,
    int ProbeTimeoutMs,
    int DepartureWarningSec,
    int LockCountdownSec,
    int UserIdleLockSec = 30
);

/// <summary>状态机内部记忆（全部为不可变值，便于单元测试与重放）。</summary>
public sealed record PresenceMachineState(
    PresenceState State = PresenceState.Unknown,
    int PresentHits = 0,
    int AbsentHits = 0,
    DateTime LastPresent = default,
    DateTime LastAnySignalAt = default,
    DateTime LastAutoLock = default,
    DateTime PendingLockAt = default,
    bool Reconnecting = false,
    int ReconnectAttempts = 0,
    DateTime ReconnectStartedAt = default,
    bool ReconnectExhausted = true,
    bool DepartureWarning = false
);

public sealed record PresenceTick(
    PresencePolicy Policy,
    IReadOnlyList<DeviceObservation> Devices,
    bool WorkstationLocked,
    bool StillPresentNow,
    DateTime Now,
    int? UserIdleSeconds = null,
    bool HoldLockOnly = false
);

public sealed record PresenceMachineResult(
    PresenceMachineState Next,
    bool Confirmed,
    bool WeakNearby,
    bool ShouldLock,
    bool ShouldPresent,
    string ActiveKey,
    int ActiveRssi,
    bool GateEnabled,
    bool DepartureWarning,
    bool LockPostponed = false,
    string LockDecision = ""
);

/// <summary>
/// 纯在场状态机：输入全部由调用方注入，不读取系统时间、配置、文件或硬件。
/// RequireConnectedLink=true 时，只有已配对且实测链路连通的授权设备才能判为 Present；
/// BLE 广播仅由调用方用于触发复检，绝不单独构成在场证据。
/// </summary>
public static class PresenceStateMachine
{
    public static PresenceMachineResult Step(PresenceTick tick, PresenceMachineState prev)
    {
        var p = tick.Policy;
        var now = tick.Now;
        bool active = p.Enabled && !p.Paused && p.RadioAvailable;

        if (!active)
        {
            return new PresenceMachineResult(
                new PresenceMachineState(State: PresenceState.Unknown, LastAutoLock: prev.LastAutoLock),
                false, false, false, false, "", -127, false, false);
        }

        int freshWindow = Math.Max(2, p.FreshEvidenceWindowSec);
        DateTime lastSignal = prev.LastAnySignalAt;
        bool confirmed = false;
        bool weakNearby = false;
        string bestKey = "";
        int bestRssi = -127;
        var connectedNow = new HashSet<string>(StringComparer.Ordinal);

        foreach (var d in tick.Devices.Where(x => x.Authorized))
        {
            if (string.IsNullOrEmpty(d.Key)) continue;
            bool pairedOk = p.RequireConnectedLink ? d.Paired : (d.Paired || d.ConfigPaired);
            bool signalFresh = d.Rssi > -127 && d.LastSeen != default &&
                               (now - d.LastSeen).TotalSeconds <= 10;
            bool freshBle = d.BleSeen.HasValue &&
                            (now - d.BleSeen.Value).TotalSeconds <= 3 &&
                            d.BleRssi >= p.UnlockRssiThreshold;

            // 仅真实一手观测刷新证据时间戳：RequireConnectedLink 下必须是实测的配对+连接；
            // 旧模式下才允许有效 RSSI / 广播续期。状态机结论与链路宽限永不刷新该时间戳，避免自证循环。
            if (p.RequireConnectedLink)
            {
                if (pairedOk && d.Connected)
                {
                    lastSignal = now;
                    connectedNow.Add(d.Key);
                }
            }
            else if ((pairedOk && d.Connected) ||
                     (signalFresh && (pairedOk || !p.StrictPairedOnly)) ||
                     (p.StrictPairedOnly && pairedOk && freshBle))
            {
                // 旧模式保留「授权设备真实 BLE 广播」作为一手证据；新模式下广播只触发复检
                lastSignal = now;
            }

            // 链路宽限（仅 RequireConnectedLink）：已配对设备在最后一次实测连接后
            // LinkGraceSec 内仍视为在场。蓝牙无线电关闭、检测暂停（调用方直接复位状态机）
            // 或取消授权（仅遍历 Authorized 观测）时立即失效。
            int graceSec = Math.Max(0, p.LinkGraceSec);
            bool linkGraceOk = p.RequireConnectedLink && pairedOk && !d.Connected &&
                               d.LastConnectedAt.HasValue &&
                               d.LastConnectedAt.Value <= now &&
                               (now - d.LastConnectedAt.Value).TotalSeconds < graceSec;

            bool evidenceFresh = lastSignal != default && (now - lastSignal).TotalSeconds <= freshWindow;
            bool connected = p.RequireConnectedLink
                ? (connectedNow.Contains(d.Key) || linkGraceOk)
                : d.Connected || (d.LastConnectedAt.HasValue &&
                                  (now - d.LastConnectedAt.Value).TotalSeconds <= Math.Max(0, p.LinkGraceSec));
            bool pokeFresh = !p.RequireConnectedLink && d.PokeOkAt.HasValue &&
                             (now - d.PokeOkAt.Value).TotalSeconds <= Math.Max(0, p.PokeFreshSec);
            bool strongSignal = !p.RequireConnectedLink && signalFresh && d.Rssi >= p.UnlockRssiThreshold;
            bool weakSignal = !p.RequireConnectedLink && signalFresh && d.Rssi >= p.LockRssiThreshold;

            bool isConfirmed;
            bool inHysteresis;
            if (p.RequireConnectedLink)
            {
                // 新策略：实测配对 + 实测 ACL 连通（或 LinkGraceSec 内最近一次实测连接的宽限）才判在场；
                // BLE 广播只触发上层复检，宽限期不刷新 LastAnySignalAt。
                isConfirmed = pairedOk && (connectedNow.Contains(d.Key) ? evidenceFresh : linkGraceOk);
                inHysteresis = false;
            }
            else
            {
                bool fastConfirm = p.StrictPairedOnly && freshBle;
                isConfirmed = pairedOk && evidenceFresh &&
                              (connected || pokeFresh || strongSignal || fastConfirm);
                bool weakOk = p.StrictPairedOnly ? pairedOk : true;
                inHysteresis = !isConfirmed && evidenceFresh &&
                               ((weakOk && (weakSignal || freshBle)) || (pairedOk && pokeFresh));
            }

            if (isConfirmed)
            {
                if (bestKey.Length == 0 || d.Rssi > bestRssi)
                {
                    bestKey = d.Key;
                    bestRssi = d.Rssi;
                }
                confirmed = true;
            }
            else if (inHysteresis)
            {
                weakNearby = true;
            }
        }

        int presentHits = confirmed ? prev.PresentHits + 1 : 0;
        int absentHits = confirmed || weakNearby ? 0 : prev.AbsentHits + 1;
        DateTime lastPresent = confirmed ? now : prev.LastPresent;

        // 离场计时锚定最后一次一手检测证据（链路宽限期不刷新 LastAnySignalAt）：
        // 检测不到预留 DepartureWarningSec（默认 20 秒），满 20 秒仍未确认在场即进入离场预警，
        // 再过 LockCountdownSec（默认 5 秒）且锁屏前复核、最终探测与用户空闲守卫均通过时才锁屏；
        // 25 秒内任一时刻重新检测到设备即恢复 Present 并清除待执行锁定。
        int warnSec = Math.Max(1, p.DepartureWarningSec);
        int countdownSec = Math.Max(1, p.LockCountdownSec);
        bool hasEvidence = lastSignal != default;
        double sinceEvidence = hasEvidence ? (now - lastSignal).TotalSeconds : double.PositiveInfinity;
        bool noDevice = !confirmed && !weakNearby;
        bool leaveWindowElapsed = noDevice && hasEvidence && sinceEvidence >= warnSec;

        // 离开前的限时重连确认：预警与倒计时期间仍持续主动重连，
        // 但绝不延长预警 + 倒计时的锁定时间表；计数仍只存在于 PresenceMachineState。
        bool canReconnect = p.AutoLock && noDevice &&
                            (prev.State == PresenceState.Present || prev.DepartureWarning);
        bool reconnecting = canReconnect;
        int reconnectAttempts = reconnecting ? prev.ReconnectAttempts : 0;
        DateTime reconnectStartedAt = reconnecting
            ? (prev.Reconnecting ? prev.ReconnectStartedAt : now)
            : default;
        int maxRetries = Math.Max(1, p.ReconnectRetryCount);
        double reconnectBudgetSec = maxRetries * Math.Max(1, p.ReconnectRetryIntervalSec) +
                                    Math.Max(2, p.ProbeTimeoutMs / 1000) + 3;
        bool reconnectExhausted = !reconnecting ||
                                  reconnectAttempts >= maxRetries ||
                                  (now - reconnectStartedAt).TotalSeconds >= reconnectBudgetSec;

        var state = prev.State;
        if (state != PresenceState.Present && presentHits >= Math.Max(1, p.PresentConfirmCount))
            state = PresenceState.Present;
        else if (state == PresenceState.Present)
        {
            if (leaveWindowElapsed)
                state = PresenceState.Absent;
        }
        else if (state == PresenceState.Unknown)
            state = PresenceState.Absent;

        // 锁屏前二次复核：调用方以最新实测链路确认手机仍在附近时取消离开与待执行锁屏
        bool cancelledByRecheck = state == PresenceState.Absent && tick.StillPresentNow;
        if (cancelledByRecheck)
        {
            state = PresenceState.Present;
            absentHits = 0;
            presentHits = Math.Max(presentHits, Math.Max(1, p.PresentConfirmCount));
            lastPresent = now;
        }

        bool warning = leaveWindowElapsed && p.AutoLock && !tick.WorkstationLocked && !cancelledByRecheck;
        bool shouldLock = false;
        bool lockPostponed = false;
        string lockDecision = "";
        DateTime pendingLockAt = (cancelledByRecheck || state == PresenceState.Present)
            ? default : prev.PendingLockAt;
        if (warning && pendingLockAt == default)
            pendingLockAt = now.AddSeconds(countdownSec);
        DateTime lastAutoLock = prev.LastAutoLock;
        if (prev.PendingLockAt != default && pendingLockAt == default)
            lockDecision = cancelledByRecheck ? "cancel_recheck"
                : state == PresenceState.Present ? "cancel_device" : "cancel_disabled";
        if (pendingLockAt != default && now >= pendingLockAt)
        {
            pendingLockAt = default;
            if (state == PresenceState.Absent && p.AutoLock && !tick.WorkstationLocked &&
                (now - lastAutoLock).TotalSeconds >= Math.Max(0, p.AutoLockCooldownSec) &&
                !tick.StillPresentNow)
            {
                if (tick.HoldLockOnly)
                {
                    // Uncached 服务查询成功仅作为「不锁屏」证据：不改在场判定、不刷新解锁证据，顺延复查
                    lockPostponed = true;
                    lockDecision = "postpone_uncached";
                    pendingLockAt = now.AddSeconds(1);
                }
                else if (tick.UserIdleSeconds.HasValue &&
                         tick.UserIdleSeconds.Value < Math.Max(1, p.UserIdleLockSec))
                {
                    // 用户仍在操作：推迟锁屏并持续复查；不刷新 lastAutoLock，也不放宽解锁条件
                    lockPostponed = true;
                    lockDecision = "postpone_idle";
                    pendingLockAt = now.AddSeconds(1);
                }
                else
                {
                    shouldLock = true;
                    lastAutoLock = now;
                    lockDecision = tick.UserIdleSeconds.HasValue ? "lock_idle" : "lock_idle_unknown";
                }
            }
        }

        bool showWarning = warning && !shouldLock;
        var next = new PresenceMachineState(
            State: state,
            PresentHits: presentHits,
            AbsentHits: absentHits,
            LastPresent: lastPresent,
            LastAnySignalAt: lastSignal,
            LastAutoLock: lastAutoLock,
            PendingLockAt: pendingLockAt,
            Reconnecting: reconnecting,
            ReconnectAttempts: reconnectAttempts,
            ReconnectStartedAt: reconnectStartedAt,
            ReconnectExhausted: reconnectExhausted,
            DepartureWarning: showWarning);

        return new PresenceMachineResult(next, confirmed, weakNearby, shouldLock, true,
            state == PresenceState.Present ? bestKey : "", bestRssi, true, showWarning,
            lockPostponed, lockDecision);
    }

    /// <summary>
    /// 异步探测失败时累加重连尝试次数。计数只存在于 PresenceMachineState，
    /// 由调用方在锁内基于最新状态做函数式更新，不再被每轮轮询的 Step 覆盖。
    /// 非重连阶段到达的迟到回调直接忽略，避免污染下一次重连周期。
    /// </summary>
    public static PresenceMachineState RecordReconnectAttempt(PresenceMachineState state, DateTime now)
    {
        if (state.State != PresenceState.Present || !state.Reconnecting) return state;
        return state with
        {
            ReconnectAttempts = state.ReconnectAttempts + 1,
            ReconnectStartedAt = state.ReconnectStartedAt == default ? now : state.ReconnectStartedAt
        };
    }

    /// <summary>探测成功或连接恢复时清零重连尝试次数。</summary>
    public static PresenceMachineState ResetReconnectAttempts(PresenceMachineState state) =>
        state with { ReconnectAttempts = 0 };
}
