using System.Globalization;
using System.Text.RegularExpressions;

namespace BtUnlock.Core;

/// <summary>state.json 中与历时检测耗时相关的字段契约：后台代理写，客户端只读展示。</summary>
public interface IDetectionCycleState
{
    double LastDetectionSeconds { get; set; }
    List<double> DetectionDurations { get; set; }
    long DetectionStartUnixMs { get; set; }
    double DetectionLiveSeconds { get; set; }
    bool LockScreenUnlockable { get; set; }
    /// <summary>最近一次提交解锁进入桌面的 UTC Unix 毫秒时间点；0 表示尚无记录。</summary>
    long LastUnlockUnixMs { get; set; }
}

/// <summary>一次锁屏周期结束时的统计结论，用于写一条不含用户名与完整 MAC 的 Info 日志。</summary>
public sealed record DetectionCycleLog(bool Accepted, string Reason, double Seconds)
{
    private static readonly Regex MacPattern = new(
        @"\b(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\b", RegexOptions.Compiled);

    public string Format()
    {
        var safeReason = MacPattern.Replace(Reason, "[MAC]");
        return Accepted
            ? $"锁屏周期结束：已记录检测用时 {Seconds:0.00} 秒（{safeReason}）"
            : $"锁屏周期结束：已丢弃检测用时（{safeReason}，耗时 {Seconds:0.00} 秒）";
    }

    public static DetectionCycleLog Recorded(double seconds, string reason) => new(true, reason, seconds);
    public static DetectionCycleLog Discarded(string reason, double seconds) => new(false, reason, seconds);
}

/// <summary>单轮轮询中历时检测协调器的结论。</summary>
public sealed record DetectionCyclePollResult(bool Restarted, bool JustUnlockable, bool UnlockableChanged);

/// <summary>
/// 「离场待确认 → 检测到设备的那轮检测开始 → 确认可解锁状态」全链路协调器（纯逻辑，时钟可注入）：
/// 离场边沿 → 重连证据与检测轮起点 → 可解锁终点冻结 → 提交解锁落盘 → state.json → 界面展示。
/// 后台代理是唯一写入者；客户端只读 state.json 并据此刷新「上次解锁时间 / 平均检测用时」。
/// </summary>
public sealed class DetectionCycleCoordinator
{
    private readonly IDetectionCycleState _state;
    private readonly Action<IDetectionCycleState>? _onStateSaved;
    private readonly Func<long> _tickMs;
    private readonly Func<long> _unixMs;
    private readonly DetectionStats _stats = new();
    private bool _cycleActive;
    private bool _cycleSampled;
    private bool _lastSnapshotUnlockable;

    public DetectionStats Stats => _stats;
    public bool CycleActive => _cycleActive;
    public bool CycleSampled => _cycleSampled;
    public bool LastSnapshotUnlockable
    {
        get => _lastSnapshotUnlockable;
        set => _lastSnapshotUnlockable = value;
    }
    public IDetectionCycleState State => _state;

    public DetectionCycleCoordinator(
        IDetectionCycleState state,
        Action<IDetectionCycleState>? onStateSaved = null,
        Func<long>? tickMs = null,
        Func<long>? unixMs = null)
    {
        _state = state;
        _onStateSaved = onStateSaved;
        _tickMs = tickMs ?? (() => Environment.TickCount64);
        _unixMs = unixMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        _stats.Restore(state.DetectionDurations, state.LastDetectionSeconds);
    }

    private void Save() => _onStateSaved?.Invoke(_state);

    /// <summary>代理启动时作废上次进程遗留的进行中起点与可解锁标记，保留历史样本与本次解锁时间点。</summary>
    public void DiscardStaleProgress(bool workstationLocked)
    {
        if (_state.DetectionStartUnixMs != 0 || _state.DetectionLiveSeconds != 0 ||
            (_state.LockScreenUnlockable && !workstationLocked))
        {
            ClearProgress();
        }
    }

    private void ClearProgress()
    {
        if (_state.DetectionStartUnixMs != 0 || _state.DetectionLiveSeconds != 0 || _state.LockScreenUnlockable)
        {
            _state.DetectionStartUnixMs = 0;
            _state.DetectionLiveSeconds = 0;
            _state.LockScreenUnlockable = false;
            Save();
        }
    }

    /// <summary>进入锁屏 / 登录界面：标记周期开始，不重置已由离场起算的原子段。</summary>
    public void Start(bool cycleAllowed, string reason)
    {
        if (!cycleAllowed) return;
        _cycleActive = true;
        _cycleSampled = false;
        _lastSnapshotUnlockable = false;
    }

    /// <summary>会话解锁、暂停或蓝牙关闭：作废本次周期，不计样本。</summary>
    public DetectionCycleLog? Cancel(string reason, bool snapshotAlreadyDelivered = false)
    {
        if (snapshotAlreadyDelivered && _stats.UnlockableSnapshotWritten)
            return Complete(reason + "（放行快照已生效）");
        bool hadCycle = _stats.Running || _cycleActive;
        double partialSeconds = hadCycle ? _stats.LiveSeconds(_tickMs()) : 0;
        _stats.Cancel();
        _cycleActive = false;
        _cycleSampled = false;
        _lastSnapshotUnlockable = false;
        ClearProgress();
        return hadCycle
            ? DetectionCycleLog.Discarded(reason + "，" + DetectionStats.ReasonText(_stats.LastDiscardReason), partialSeconds)
            : null;
    }

    /// <summary>原子段异常中止：废弃已累计起点与分段，从当前时刻重起，不写样本。</summary>
    public void Restart(bool cycleAllowed, string reason)
    {
        if (!cycleAllowed) return;
        _stats.Restart(_tickMs());
        _cycleActive = true;
        _cycleSampled = false;
        _lastSnapshotUnlockable = false;
        _state.DetectionStartUnixMs = _unixMs();
        _state.DetectionLiveSeconds = 0;
        _state.LockScreenUnlockable = false;
        Save();
    }

    /// <summary>
    /// 提交解锁进入桌面瞬间记录「上次解锁时间」，并把最后一次完整的
    /// 「检测到设备的那轮检测开始 → 确认可解锁」原子段计入平均；返回本次周期的 Info 日志结论。
    /// </summary>
    public DetectionCycleLog? Complete(string reason)
    {
        bool hadCycle = _stats.Running || _cycleActive || _cycleSampled ||
                        _stats.UnlockableSnapshotWritten || _stats.DeviceDetected;
        if (!hadCycle) return null;
        long startTick = _stats.StartTickMs;
        long deviceTick = _stats.DeviceTickMs;
        long endTick = _stats.UnlockableTickMs;
        var detectSec = _stats.DetectionPhaseSeconds;
        var confirmSec = _stats.RecognitionPhaseSeconds(endTick);
        string fullReason = $"{reason}（本次检测 {detectSec:0.0} + 确认可解锁 {confirmSec:0.0}）";
        bool accepted = _stats.Complete();
        _cycleActive = false;
        _cycleSampled = true;
        _lastSnapshotUnlockable = false;
        _state.LastUnlockUnixMs = _unixMs();
        ClearProgress();
        if (accepted)
        {
            _state.LastDetectionSeconds = _stats.LastSeconds;
            _state.DetectionDurations.Add(_stats.LastSeconds);
            while (_state.DetectionDurations.Count > 30) _state.DetectionDurations.RemoveAt(0);
            Save();
            return DetectionCycleLog.Recorded(_stats.LastSeconds, fullReason);
        }
        double seconds = endTick > 0 && endTick >= startTick
            ? (endTick - startTick) / 1000.0
            : (deviceTick > startTick ? (deviceTick - startTick) / 1000.0 : 0);
        Save();
        return DetectionCycleLog.Discarded(fullReason + "，" + DetectionStats.ReasonText(_stats.LastDiscardReason), seconds);
    }

    /// <summary>对应 CheckSessionTransition 的锁定/解锁边沿。</summary>
    public DetectionCycleLog? OnSessionTransition(
        bool wasLocked, bool isLocked, bool cycleAllowed, string reason)
    {
        if (wasLocked == isLocked) return null;
        if (isLocked)
        {
            Start(cycleAllowed, reason);
            return null;
        }
        var log = Complete(reason);
        if (_state.LockScreenUnlockable || _state.DetectionLiveSeconds != 0)
        {
            _state.LockScreenUnlockable = false;
            _state.DetectionLiveSeconds = 0;
            Save();
        }
        return log;
    }

    /// <summary>
    /// 对应 PollOnceAsync 中离场/重连/可解锁终点判定的统一处理。
    /// roundStartTickMs 为本轮检测开始的单调时刻：发现设备时用它覆盖离场占位起点。
    /// </summary>
    public DetectionCyclePollResult OnPoll(
        bool lockScreenContext,
        bool detectionActive,
        bool reconnectObserved,
        bool unlockable,
        bool stateWasPresent, bool stateIsAbsent,
        bool hardLinkLost, bool departureWarningStarted,
        long roundStartTickMs = 0)
    {
        bool restarted = false;
        // 离场边沿（Present → Absent）：开启/重开待确认原子段，离场时刻仅作占位起点，桌面与锁屏均适用
        if (detectionActive && stateWasPresent && stateIsAbsent)
        {
            long tick = _tickMs();
            if (_stats.Running) _stats.Restart(tick);
            else _stats.Start(tick);
            _state.DetectionStartUnixMs = _unixMs();
            _state.DetectionLiveSeconds = 0;
            _state.LockScreenUnlockable = false;
            Save();
            restarted = true;
        }
        else if (lockScreenContext)
        {
            bool anomaly = DetectionAnomaly.ShouldRestart(
                cycleRelevant: _stats.Running || _cycleSampled,
                wasUnlockable: _lastSnapshotUnlockable, unlockable,
                stateWasPresent: stateWasPresent,
                stateIsAbsent: stateIsAbsent,
                hardLinkLost: hardLinkLost,
                departureWarningStarted: departureWarningStarted);
            if (anomaly)
            {
                _stats.Cancel();
                ClearProgress();
                restarted = true;
            }
        }
        if (!lockScreenContext) _lastSnapshotUnlockable = false;

        // 离场后检测到重新连接上：以本轮检测开始时刻覆盖起点，只记录一次中点
        if (detectionActive && _stats.Running && reconnectObserved)
            _stats.MarkDeviceDetected(_tickMs(), roundStartTickMs);

        bool justUnlockable = unlockable && !_lastSnapshotUnlockable;
        _lastSnapshotUnlockable = unlockable;
        bool unlockableChanged = _state.LockScreenUnlockable != unlockable;
        if (justUnlockable)
        {
            if (lockScreenContext && _stats.Running)
            {
                long tickNow = _tickMs();
                if (!_stats.DeviceDetected) _stats.MarkDeviceDetected(tickNow, roundStartTickMs);
                _stats.MarkUnlockableSnapshot(tickNow);
                _state.DetectionLiveSeconds = _stats.LiveSeconds(tickNow);
                _state.LockScreenUnlockable = unlockable;
                Save();
            }
            else if (unlockableChanged)
            {
                _state.LockScreenUnlockable = unlockable;
                Save();
            }
        }
        else if (unlockableChanged)
        {
            _state.LockScreenUnlockable = unlockable;
            Save();
        }
        return new DetectionCyclePollResult(restarted, justUnlockable, unlockableChanged);
    }
}

/// <summary>界面「当前状态」卡片中统计备注的文案分支。</summary>
public enum DetectionNoteKind
{
    RadioOff,
    Paused,
    Summary,
    None
}

public static class DetectionCycleDisplay
{
    /// <summary>把本次解锁的 UTC Unix 毫秒时间点格式化为本地 HH:mm:ss；无记录时返回空串。</summary>
    public static string FormatUnlockTime(long lastUnlockUnixMs) =>
        lastUnlockUnixMs <= 0
            ? ""
            : DateTimeOffset.FromUnixTimeMilliseconds(lastUnlockUnixMs)
                .ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    public static DetectionNoteKind ResolveNoteKind(bool radioOff, bool paused)
    {
        if (radioOff) return DetectionNoteKind.RadioOff;
        if (paused) return DetectionNoteKind.Paused;
        return DetectionNoteKind.Summary;
    }

    public static string NoteKeyFor(DetectionNoteKind kind) => kind switch
    {
        DetectionNoteKind.RadioOff => "detect_note_radio_off",
        DetectionNoteKind.Paused => "detect_note_paused",
        DetectionNoteKind.Summary => "detect_note",
        _ => "detect_note_none"
    };
}
