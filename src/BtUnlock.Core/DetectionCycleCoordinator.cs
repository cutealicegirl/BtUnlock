using System.Text.RegularExpressions;

namespace BtUnlock.Core;

/// <summary>state.json 中与锁屏识别耗时相关的字段契约：后台代理写，客户端只读展示。</summary>
public interface IDetectionCycleState
{
    double LastDetectionSeconds { get; set; }
    List<double> DetectionDurations { get; set; }
    long DetectionStartUnixMs { get; set; }
    double DetectionLiveSeconds { get; set; }
    bool LockScreenUnlockable { get; set; }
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
            ? $"锁屏周期结束：已记录识别耗时 {Seconds:0.00} 秒（{safeReason}）"
            : $"锁屏周期结束：已丢弃识别耗时（{safeReason}，耗时 {Seconds:0.00} 秒）";
    }

    public static DetectionCycleLog Recorded(double seconds, string reason) => new(true, reason, seconds);
    public static DetectionCycleLog Discarded(string reason, double seconds) => new(false, reason, seconds);
}

/// <summary>单轮轮询中识别耗时协调器的结论。</summary>
public sealed record DetectionCyclePollResult(bool Restarted, bool JustUnlockable, bool UnlockableChanged);

/// <summary>
/// 锁屏识别耗时全链路协调器（纯逻辑，时钟可注入）：
/// CheckSessionTransition → 异常边沿判定 → 可解锁终点冻结 → CompleteDetectionCycle → state.json → 界面展示。
/// 后台代理是唯一写入者；客户端只读 state.json 并据此刷新「本次 / 平均」。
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
    private bool _holding;
    private DateTime _holdUntil = DateTime.MinValue;

    public DetectionStats Stats => _stats;
    public bool CycleActive => _cycleActive;
    public bool CycleSampled => _cycleSampled;
    /// <summary>锁屏后强制断连、等待 N 秒才开始检测设备的保持期。</summary>
    public bool HoldActive => _holding;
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

    /// <summary>代理启动时作废上次进程遗留的进行中起点与可解锁标记（锁屏中保留有效放行标记）。</summary>
    public void DiscardStaleProgress(bool workstationLocked)
    {
        if (_state.DetectionStartUnixMs != 0 || _state.DetectionLiveSeconds != 0 ||
            (_state.LockScreenUnlockable && !workstationLocked))
        {
            _state.DetectionStartUnixMs = 0;
            _state.DetectionLiveSeconds = 0;
            _state.LockScreenUnlockable = false;
            Save();
        }
    }

    /// <summary>
    /// 锁屏后进入「强制断连 + 停留 N 秒」保持期：不清空历史样本，
    /// 但作废任何进行中的起点与放行标记，保持期内不检测、不计时、不放行。
    /// </summary>
    public void BeginHold(DateTime now, double delaySeconds)
    {
        _holding = true;
        _holdUntil = now.AddSeconds(Math.Max(0, delaySeconds));
        _stats.Cancel();
        _cycleActive = false;
        _cycleSampled = false;
        _lastSnapshotUnlockable = false;
        ClearProgress();
    }

    /// <summary>保持期是否已到时；到时后由调用方恢复链路并调用 Start 开始一次检测周期。</summary>
    public bool TryEndHold(DateTime now)
    {
        if (!_holding || now < _holdUntil) return false;
        _holding = false;
        _holdUntil = DateTime.MinValue;
        return true;
    }

    /// <summary>保持期内用户已提交解锁进入桌面：立即结束保持期且不写样本。</summary>
    public void EndHold()
    {
        _holding = false;
        _holdUntil = DateTime.MinValue;
        _stats.Cancel();
        _cycleActive = false;
        _cycleSampled = false;
        _lastSnapshotUnlockable = false;
        ClearProgress();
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

    /// <summary>进入锁屏 / 登录界面后启动一次锁屏识别计时（统计的唯一合法起点）。</summary>
    public void Start(bool cycleAllowed, string reason)
    {
        if (!cycleAllowed || _holding) return;
        _stats.Start(_tickMs());
        _cycleActive = true;
        _cycleSampled = false;
        _lastSnapshotUnlockable = false;
        _state.DetectionStartUnixMs = _unixMs();
        _state.DetectionLiveSeconds = 0;
        _state.LockScreenUnlockable = false;
        Save();
    }

    /// <summary>会话解锁、暂停或蓝牙关闭：作废本次锁屏周期，不计样本；已交付放行快照时改为落盘完成。</summary>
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
        if (_state.DetectionStartUnixMs != 0 || _state.DetectionLiveSeconds != 0 || _state.LockScreenUnlockable)
        {
            _state.DetectionStartUnixMs = 0;
            _state.DetectionLiveSeconds = 0;
            _state.LockScreenUnlockable = false;
            Save();
        }
        return hadCycle
            ? DetectionCycleLog.Discarded(reason + "，" + DetectionStats.ReasonText(_stats.LastDiscardReason), partialSeconds)
            : null;
    }

    /// <summary>原子过程异常中止：废弃已累计起点与分段，从当前时刻重起，不写样本。</summary>
    public void Restart(bool cycleAllowed, string reason)
    {
        if (!cycleAllowed || _holding) return;
        _stats.Restart(_tickMs());
        _cycleActive = true;
        _cycleSampled = false;
        _lastSnapshotUnlockable = false;
        _state.DetectionStartUnixMs = _unixMs();
        _state.DetectionLiveSeconds = 0;
        _state.LockScreenUnlockable = false;
        Save();
    }

    /// <summary>提交解锁进入桌面瞬间落盘并刷新「本次 / 平均」；返回本次周期的 Info 日志结论。</summary>
    public DetectionCycleLog? Complete(string reason)
    {
        bool hadCycle = _stats.Running || _cycleActive || _stats.UnlockableSnapshotWritten;
        if (!hadCycle) return null;
        long endTick = _stats.UnlockableTickMs;
        long startTick = _stats.StartTickMs;
        var detectSec = _stats.DetectionPhaseSeconds;
        string fullReason = $"{reason}（检测 {detectSec:0.0} + 识别 {_stats.RecognitionPhaseSeconds(endTick):0.0}）";
        bool accepted = _stats.Complete();
        _cycleActive = false;
        _cycleSampled = true;
        _state.DetectionStartUnixMs = 0;
        _state.DetectionLiveSeconds = 0;
        if (accepted)
        {
            _state.LastDetectionSeconds = _stats.LastSeconds;
            _state.DetectionDurations.Add(_stats.LastSeconds);
            while (_state.DetectionDurations.Count > 30) _state.DetectionDurations.RemoveAt(0);
        }
        Save();
        double seconds = accepted
            ? _stats.LastSeconds
            : endTick > 0 && endTick >= startTick ? (endTick - startTick) / 1000.0 : 0;
        return accepted
            ? DetectionCycleLog.Recorded(seconds, fullReason)
            : DetectionCycleLog.Discarded(fullReason + "，" + DetectionStats.ReasonText(_stats.LastDiscardReason), seconds);
    }

    /// <summary>对应 CheckSessionTransition 的锁定/解锁边沿；lockDelaySeconds &gt; 0 时先进入强制断连保持期。</summary>
    public DetectionCycleLog? OnSessionTransition(
        bool wasLocked, bool isLocked, bool cycleAllowed, string reason,
        DateTime now = default, double lockDelaySeconds = 0)
    {
        if (wasLocked == isLocked) return null;
        if (isLocked)
        {
            if (cycleAllowed && lockDelaySeconds > 0)
                BeginHold(now, lockDelaySeconds);
            else
                Start(cycleAllowed, reason);
            return null;
        }
        if (_holding) EndHold();
        var log = Cancel(reason, snapshotAlreadyDelivered: true);
        if (_state.LockScreenUnlockable || _state.DetectionLiveSeconds != 0)
        {
            _state.LockScreenUnlockable = false;
            _state.DetectionLiveSeconds = 0;
            Save();
        }
        return log;
    }

    /// <summary>对应 PollOnceAsync 中放行快照写入前的异常边沿判定与终点冻结。</summary>
    public DetectionCyclePollResult OnPoll(
        bool lockScreenContext, bool cycleAllowed,
        bool unlockable, bool stateWasPresent, bool stateIsAbsent,
        bool hardLinkLost, bool departureWarningStarted, string restartReason)
    {
        // 锁屏保持期内强制下线：不判异常、不重启、不置可解锁、不冻结终点
        if (_holding)
        {
            _lastSnapshotUnlockable = false;
            return new DetectionCyclePollResult(false, false, false);
        }
        if (!lockScreenContext) _lastSnapshotUnlockable = false;
        bool anomaly = lockScreenContext && DetectionAnomaly.ShouldRestart(
            cycleRelevant: _stats.Running || _cycleSampled,
            wasUnlockable: _lastSnapshotUnlockable, unlockable,
            stateWasPresent: stateWasPresent,
            stateIsAbsent: stateIsAbsent,
            hardLinkLost: hardLinkLost,
            departureWarningStarted: departureWarningStarted);
        if (anomaly) Restart(cycleAllowed, restartReason);
        bool justUnlockable = unlockable && !_lastSnapshotUnlockable;
        _lastSnapshotUnlockable = unlockable;
        bool unlockableChanged = _state.LockScreenUnlockable != unlockable;
        if (justUnlockable)
        {
            if (lockScreenContext && _cycleActive && _stats.Running)
            {
                long tickNow = _tickMs();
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
        return new DetectionCyclePollResult(anomaly, justUnlockable, unlockableChanged);
    }
}

/// <summary>界面「检测耗时」文案分支与 state.json 实时耗时解析（与 MainWindow.RefreshStatus 对齐）。</summary>
public enum DetectionNoteKind
{
    RadioOff,
    Paused,
    Live,
    Last,
    None
}

public static class DetectionCycleDisplay
{
    public static double CurrentSeconds(IDetectionCycleState state, long nowUnixMs)
    {
        if (state.DetectionLiveSeconds > 0)
            return Math.Min(state.DetectionLiveSeconds, DetectionStats.MaxSampleSeconds);
        long startMs = state.DetectionStartUnixMs;
        if (startMs <= 0) return 0;
        double sec = (nowUnixMs - startMs) / 1000.0;
        return sec < 0 ? 0 : Math.Min(sec, DetectionStats.MaxSampleSeconds);
    }

    public static DetectionNoteKind ResolveNoteKind(
        bool radioOff, bool paused, bool workstationLocked,
        double currentDetectionSeconds, double lastSeconds)
    {
        if (radioOff) return DetectionNoteKind.RadioOff;
        if (paused) return DetectionNoteKind.Paused;
        if (workstationLocked && currentDetectionSeconds > 0) return DetectionNoteKind.Live;
        if (lastSeconds >= 0) return DetectionNoteKind.Last;
        return DetectionNoteKind.None;
    }

    public static string NoteKeyFor(DetectionNoteKind kind) => kind switch
    {
        DetectionNoteKind.RadioOff => "detect_note_radio_off",
        DetectionNoteKind.Paused => "detect_note_paused",
        DetectionNoteKind.Live => "detect_note_live",
        DetectionNoteKind.Last => "detect_note",
        _ => "detect_note_none"
    };
}
