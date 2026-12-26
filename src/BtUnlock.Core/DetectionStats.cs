namespace BtUnlock.Core;

/// <summary>
/// 检测用时统计（纯逻辑，使用单调毫秒时钟，便于单测）。
/// 统计口径是「检测到设备的那一轮检测开始 → 检测到设备 → 确认可解锁状态」这一不可中断的原子时间段：
/// 离场（Present → Absent）只用于开启待确认段，离场后到成功检测开始的等待时间一律不计入；
/// 起点为检测到设备那一轮轮询/扫描的开始时刻，终点为最后一次确认满足 CP 放行条件（可解锁状态）的瞬间，
/// 提交解锁前停留在可解锁界面的时间同样不计入。
/// 只有「每次提交解锁前最后一次」完整原子过程才会计入平均值；中途任何异常
/// （设备再次离场、链路丢失、放行失效、检测抛异常）都会废弃此前累计的起点与分段。
/// 桌面常驻阶段既不置为「可解锁」，也不启动/重启/完成原子计时。
/// 仅后台权威代理计时并写入 state.json，客户端只读展示，避免两套时钟造成数值不更新或错误。
/// </summary>
public sealed class DetectionStats
{
    public const double MaxSampleSeconds = 600;
    public const int MaxSignalAgeSec = 8;
    private const int MaxSamples = 30;
    private readonly List<double> _samples = new();
    private long _startTickMs;
    private long _deviceTickMs;
    private long _unlockableTickMs;
    private bool _running;

    /// <summary>最近一次有效检测用时（秒）；无样本时为 -1。仅用于兼容历史状态与日志。</summary>
    public double LastSeconds { get; private set; } = -1;

    public IReadOnlyList<double> Samples => _samples;

    /// <summary>历史平均检测用时（秒）；无样本时为 -1。</summary>
    public double AverageSeconds => _samples.Count == 0 ? -1 : _samples.Average();

    /// <summary>是否存在进行中的「离场待确认 → 检测 → 可解锁」原子段。</summary>
    public bool Running => _running;

    /// <summary>离场后是否已检测到重新连接上。</summary>
    public bool DeviceDetected => _deviceTickMs != 0;

    /// <summary>本次锁屏周期内原子段因再次离场或异常重起的次数（不含首次 Start）。</summary>
    public int RestartCount { get; private set; }

    /// <summary>是否已经确认可解锁状态；确认瞬间即到达计时终点。</summary>
    public bool UnlockableSnapshotWritten => _unlockableTickMs != 0;

    /// <summary>最后一次确认可解锁的单调时刻（毫秒）；0 表示本原子段尚未确认可解锁。</summary>
    public long UnlockableTickMs => _unlockableTickMs;

    /// <summary>当前原子段有效起点的单调时刻（毫秒；检测到设备前为离场时刻，检测到设备后覆盖为该轮检测开始时刻）。</summary>
    public long StartTickMs => _startTickMs;

    /// <summary>检测到重新连接上的单调时刻（毫秒）；0 表示尚未检测到。</summary>
    public long DeviceTickMs => _deviceTickMs;

    /// <summary>上一次 Complete() 丢弃样本的原因；用于锁屏周期结束 Info 日志。</summary>
    public DetectionSampleDiscardReason LastDiscardReason { get; private set; } =
        DetectionSampleDiscardReason.NotRunning;

    /// <summary>离场边沿：开启一次待确认原子段，临时以离场时刻占位；检测到设备时将由该轮检测开始时刻覆盖。</summary>
    public void Start(long nowTickMs)
    {
        _startTickMs = nowTickMs;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
        _running = true;
    }

    /// <summary>
    /// 记录检测到设备那一轮检测的开始与发现时刻：把起点覆盖为该轮检测开始时刻，
    /// 从而剔除离场后到该轮检测开始前的全部等待时间。
    /// roundStartTickMs 为 0 时按发现时刻起算（兼容未提供轮询起点的调用）。
    /// </summary>
    public void MarkDeviceDetected(long nowTickMs, long roundStartTickMs = 0)
    {
        if (!_running || _deviceTickMs != 0 || nowTickMs < _startTickMs) return;
        if (roundStartTickMs > 0)
        {
            if (nowTickMs < roundStartTickMs) return;
            // 用发现设备那轮检测的开始时刻覆盖离场占位起点
            _startTickMs = roundStartTickMs;
        }
        _deviceTickMs = nowTickMs;
    }

    /// <summary>记录满足 CP 放行条件、确认可解锁状态的时刻（计时终点）；必须先检测到重新连接上。</summary>
    public void MarkUnlockableSnapshot(long nowTickMs)
    {
        if (!_running || _deviceTickMs == 0 || _unlockableTickMs != 0 || nowTickMs < _deviceTickMs) return;
        _unlockableTickMs = nowTickMs;
    }

    /// <summary>
    /// 原子段异常中止后的复位入口：从当前时刻重新以离场占位起点起算，清空重连/确认锚点，
    /// 保持计时运行且不写样本。重启前的中间耗时一律不计入统计。
    /// </summary>
    public void Restart(long nowTickMs)
    {
        _startTickMs = nowTickMs;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
        _running = true;
        RestartCount++;
    }

    /// <summary>作废本次计时（会话已解锁 / 检测暂停 / 蓝牙关闭 / 可解锁失效），不写入样本。</summary>
    public void Cancel()
    {
        LastDiscardReason = _unlockableTickMs == 0
            ? (_deviceTickMs == 0
                ? DetectionSampleDiscardReason.NoReconnect
                : DetectionSampleDiscardReason.NoUnlockableSnapshot)
            : DetectionSampleDiscardReason.Cancelled;
        _running = false;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
    }

    public void Stop() => _running = false;

    /// <summary>实时检测用时（秒）：确认可解锁后立即冻结在该终点，停留时间不继续累加。</summary>
    public double LiveSeconds(long nowTickMs)
    {
        if (!_running) return 0;
        long end = _unlockableTickMs != 0 ? _unlockableTickMs : nowTickMs;
        var sec = (end - _startTickMs) / 1000.0;
        if (sec < 0) return 0;
        return Math.Min(sec, MaxSampleSeconds);
    }

    /// <summary>检测到设备的那一轮检测本身耗时（秒）；尚未检测到设备时为 0。</summary>
    public double DetectionPhaseSeconds => _deviceTickMs == 0 ? 0 : Math.Max(0, (_deviceTickMs - _startTickMs) / 1000.0);

    /// <summary>从检测到设备到确认可解锁的耗时（秒）；尚未检测到设备时为 0。</summary>
    public double RecognitionPhaseSeconds(long nowTickMs) =>
        _deviceTickMs == 0 ? 0 : Math.Max(0, ((_unlockableTickMs != 0 ? _unlockableTickMs : nowTickMs) - _deviceTickMs) / 1000.0);

    /// <summary>
    /// 完成一次检测并记录样本：要求「检测到设备的那轮检测开始 → 检测到设备 → 确认可解锁」齐全，
    /// 起点已剔除离场等待时间，终点严格是最后一次确认可解锁的瞬间，提交前的停留时间不参与计算；
    /// 未完成链条或超过上限一律丢弃。
    /// </summary>
    public bool Complete()
    {
        bool wasRunning = _running;
        long startTick = _startTickMs;
        long deviceTick = _deviceTickMs;
        long endTick = _unlockableTickMs;
        _running = false;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
        if (!wasRunning) { LastDiscardReason = DetectionSampleDiscardReason.NotRunning; return false; }
        if (deviceTick == 0) { LastDiscardReason = DetectionSampleDiscardReason.NoReconnect; return false; }
        if (endTick == 0) { LastDiscardReason = DetectionSampleDiscardReason.NoUnlockableSnapshot; return false; }
        if (deviceTick < startTick || endTick < deviceTick)
        { LastDiscardReason = DetectionSampleDiscardReason.ClockRollback; return false; }
        double sec = (endTick - startTick) / 1000.0;
        if (sec >= MaxSampleSeconds) { LastDiscardReason = DetectionSampleDiscardReason.TooLong; return false; }
        LastDiscardReason = DetectionSampleDiscardReason.None;
        LastSeconds = sec;
        _samples.Add(sec);
        while (_samples.Count > MaxSamples) _samples.RemoveAt(0);
        return true;
    }

    public static string ReasonText(DetectionSampleDiscardReason reason) => reason switch
    {
        DetectionSampleDiscardReason.NotRunning => "本次解锁周期未发生离场",
        DetectionSampleDiscardReason.NoReconnect => "未检测到重新连接",
        DetectionSampleDiscardReason.NoUnlockableSnapshot => "未确认可解锁状态",
        DetectionSampleDiscardReason.ClockRollback => "时钟回退",
        DetectionSampleDiscardReason.TooLong => "耗时超过有效样本上限",
        DetectionSampleDiscardReason.Cancelled => "周期已作废",
        _ => "未知原因"
    };

    /// <summary>从 state.json 恢复历史样本（代理重启时不丢失平均值）；口径版本升级时可传空集合清空。</summary>
    public void Restore(IEnumerable<double> history, double lastSeconds)
    {
        _samples.Clear();
        foreach (var s in history)
            if (s >= 0 && s < MaxSampleSeconds) _samples.Add(s);
        while (_samples.Count > MaxSamples) _samples.RemoveAt(0);
        LastSeconds = lastSeconds >= 0 && lastSeconds < MaxSampleSeconds
            ? lastSeconds
            : (_samples.Count > 0 ? _samples[^1] : -1);
    }
}

public enum DetectionSampleDiscardReason
{
    None,
    NotRunning,
    NoReconnect,
    NoUnlockableSnapshot,
    ClockRollback,
    TooLong,
    Cancelled
}

/// <summary>
/// 与凭据提供程序 LoadPresence 放行条件严格对齐的纯判定，
/// 用于确定「已确认可通过鼠标或键盘操作解锁」的准确计时终点。
/// 「可解锁」只在锁屏 / 登录界面生效：桌面侧无论设备是否在场都不得返回 true。
/// </summary>
public static class UnlockablePresence
{
    public static bool IsReady(
        bool lockScreenContext,
        string? state, string? mac, bool enabled, bool radioOk, bool connected,
        long signalAtUnixSec, long nowUnixSec,
        bool requireConnectedLink = true, int maxSignalAgeSec = DetectionStats.MaxSignalAgeSec)
    {
        if (!lockScreenContext) return false;
        if (!string.Equals(state, "Present", StringComparison.Ordinal)) return false;
        if (string.IsNullOrWhiteSpace(mac)) return false;
        if (!enabled || !radioOk) return false;
        if (requireConnectedLink && !connected) return false;
        if (signalAtUnixSec <= 0) return false;
        long age = nowUnixSec - signalAtUnixSec;
        return age >= -30 && age <= maxSignalAgeSec;
    }
}

/// <summary>
/// 原子段的异常边沿判定（纯逻辑）：
/// 只要当前仍满足放行条件（unlockable=true），即使物理链路断开、处于宽限期或离场预警起始，
/// 已记录的起点与可解锁终点都保持不变，绝不重启计时；只有「可解锁」真正失效才必须重起整个原子过程。
/// 原子段尚未到达可解锁时，设备突然下线/不在场、实测链路断开、离场预警起始同样重起。
/// 仅判定「边沿」，设备自锁屏起一直不在场的等待阶段不会反复重置起点。
/// </summary>
public static class DetectionAnomaly
{
    public static bool ShouldRestart(
        bool cycleRelevant,
        bool wasUnlockable, bool unlockable,
        bool stateWasPresent, bool stateIsAbsent,
        bool hardLinkLost, bool departureWarningStarted)
    {
        if (!cycleRelevant) return false;
        if (unlockable) return false;
        if (wasUnlockable && !unlockable) return true;
        return (stateWasPresent && stateIsAbsent) || hardLinkLost || departureWarningStarted;
    }
}

/// <summary>
/// 客户端读取 state.json 时的统计快照签名：只要本次解锁时间点、平均样本条数/值或进行中起点变化，
/// 就立即通知界面刷新，不再等待 500ms / 3s 的 UI 定时器轮询。
/// </summary>
public static class DetectionStatsView
{
    public readonly record struct Signature(double LastSeconds, int Count, double TailSeconds, long StartUnixMs,
        double LiveSeconds, long LastUnlockUnixMs);

    public static Signature Of(double lastSeconds, IReadOnlyList<double> samples, long startUnixMs,
        double liveSeconds = 0, long lastUnlockUnixMs = 0) =>
        new(lastSeconds, samples.Count, samples.Count > 0 ? samples[^1] : -1, startUnixMs, liveSeconds, lastUnlockUnixMs);
}
