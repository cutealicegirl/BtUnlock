namespace BtUnlock.Core;

/// <summary>
/// 识别耗时统计（纯逻辑，使用单调毫秒时钟，便于单测）。
/// 统计口径是锁屏会话内一次不可中断的原子过程：
/// 已锁定后「第一次开始检测设备」→ 检测到授权设备 → 「最后一次把状态置为可解锁状态」。
/// 提交解锁之前停留在可解锁界面的时间一律不计入；原子过程中一旦出现任何异常
/// （设备突然下线/不在场、链路丢失、放行失效、检测抛异常），已累计的起点与分段全部作废，
/// 必须从当前时刻重新起算一次完整原子过程，不写样本；
/// 每次成功提交解锁进入桌面时刷新「本次 / 平均」，取本次锁屏会话最后一次完整原子过程的耗时。
/// 原子过程只存在于锁屏 / 登录界面：桌面常驻阶段既不置为「可解锁」，也不启动/重启/完成原子计时。
/// 仅后台权威代理计时并写入 state.json，客户端只读展示，避免两套时钟造成数值不更新或错误。
/// </summary>
public sealed class DetectionStats
{
    public const double MaxSampleSeconds = 600;
    public const int MaxSignalAgeSec = 8;
    private const double MinSampleSeconds = 0.05;
    private const int MaxSamples = 30;
    private readonly List<double> _samples = new();
    private long _startTickMs;
    private long _deviceTickMs;
    private long _unlockableTickMs;
    private bool _running;

    /// <summary>最近一次有效识别耗时（秒）；无样本时为 -1。</summary>
    public double LastSeconds { get; private set; } = -1;

    public IReadOnlyList<double> Samples => _samples;

    /// <summary>历史平均识别耗时（秒）；无样本时为 -1。</summary>
    public double AverageSeconds => _samples.Count == 0 ? -1 : _samples.Average();

    /// <summary>是否存在进行中的锁屏识别周期。</summary>
    public bool Running => _running;

    /// <summary>本次原子过程是否已记录到一手授权设备证据。</summary>
    public bool DeviceDetected => _deviceTickMs != 0;

    /// <summary>本次锁屏内原子过程因异常重起的次数（不含首次 Start）。</summary>
    public int RestartCount { get; private set; }

    /// <summary>是否已经写出满足 CP 放行条件的快照；写出瞬间即到达计时终点。</summary>
    public bool UnlockableSnapshotWritten => _unlockableTickMs != 0;

    /// <summary>最后一次把状态置为可解锁的单调时刻（毫秒）；0 表示本原子过程尚未置为可解锁。</summary>
    public long UnlockableTickMs => _unlockableTickMs;

    /// <summary>当前原子过程起点的单调时刻（毫秒）。</summary>
    public long StartTickMs => _startTickMs;

    /// <summary>上一次 Complete() 丢弃样本的原因；用于锁屏周期结束 Info 日志。</summary>
    public DetectionSampleDiscardReason LastDiscardReason { get; private set; } =
        DetectionSampleDiscardReason.NotRunning;

    /// <summary>开始一次锁屏检测计时（仅进入锁屏 / 登录界面时调用）。</summary>
    public void Start(long nowTickMs)
    {
        _startTickMs = nowTickMs;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
        _running = true;
    }

    /// <summary>记录首次检测到授权设备的时刻，用于拆分为「检测」与「识别」两段。</summary>
    public void MarkDeviceDetected(long nowTickMs)
    {
        if (!_running || _deviceTickMs != 0 || nowTickMs < _startTickMs) return;
        _deviceTickMs = nowTickMs;
    }

    /// <summary>记录满足 CP 放行条件的快照写出时刻（计时终点的最早锚点）。</summary>
    public void MarkUnlockableSnapshot(long nowTickMs)
    {
        if (!_running || _unlockableTickMs != 0 || nowTickMs < _startTickMs) return;
        _unlockableTickMs = nowTickMs;
    }

    /// <summary>
    /// 原子过程异常中止后的唯一复位入口：从当前时刻重新起算，清空起点、检测/识别分段与放行锚点，
    /// 保持计时运行且不写样本。重启前的中间耗时（含此前停留在可解锁界面的时间）一律不计入统计。
    /// </summary>
    public void Restart(long nowTickMs)
    {
        _startTickMs = nowTickMs;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
        _running = true;
        RestartCount++;
    }

    /// <summary>作废本次计时（会话已解锁 / 检测暂停 / 蓝牙关闭），不写入样本。</summary>
    public void Cancel()
    {
        LastDiscardReason = _unlockableTickMs == 0
            ? DetectionSampleDiscardReason.NoUnlockableSnapshot
            : DetectionSampleDiscardReason.Cancelled;
        _running = false;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
    }

    public void Stop() => _running = false;

    /// <summary>实时检测耗时（秒）：置为可解锁后立即冻结在该终点，停留时间不继续累加。</summary>
    public double LiveSeconds(long nowTickMs)
    {
        if (!_running) return 0;
        long end = _unlockableTickMs != 0 ? _unlockableTickMs : nowTickMs;
        var sec = (end - _startTickMs) / 1000.0;
        if (sec < 0) return 0;
        return Math.Min(sec, MaxSampleSeconds);
    }

    /// <summary>从开始检测到检测到设备的耗时（秒）；尚未检测到设备时为 0。</summary>
    public double DetectionPhaseSeconds => _deviceTickMs == 0 ? 0 : Math.Max(0, (_deviceTickMs - _startTickMs) / 1000.0);

    /// <summary>从检测到设备到置为可解锁的耗时（秒）；尚未检测到设备时为 0。</summary>
    public double RecognitionPhaseSeconds(long nowTickMs) =>
        _deviceTickMs == 0 ? 0 : Math.Max(0, (nowTickMs - _deviceTickMs) / 1000.0);

    /// <summary>
    /// 完成一次识别并记录样本：终点严格是「最后一次置为可解锁」的瞬间，
    /// 提交前的停留时间不参与计算；未置为可解锁、过短（含 0 毫秒）、超长或时钟回退一律丢弃。
    /// </summary>
    public bool Complete()
    {
        bool wasRunning = _running;
        long endTick = _unlockableTickMs;
        _running = false;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
        if (!wasRunning) { LastDiscardReason = DetectionSampleDiscardReason.NotRunning; return false; }
        if (endTick == 0) { LastDiscardReason = DetectionSampleDiscardReason.NoUnlockableSnapshot; return false; }
        if (endTick < _startTickMs) { LastDiscardReason = DetectionSampleDiscardReason.ClockRollback; return false; }
        long delta = endTick - _startTickMs;
        double sec = delta / 1000.0;
        if (sec < MinSampleSeconds) { LastDiscardReason = DetectionSampleDiscardReason.TooShort; return false; }
        if (sec >= MaxSampleSeconds) { LastDiscardReason = DetectionSampleDiscardReason.TooLong; return false; }
        LastDiscardReason = DetectionSampleDiscardReason.None;
        LastSeconds = sec;
        _samples.Add(sec);
        while (_samples.Count > MaxSamples) _samples.RemoveAt(0);
        return true;
    }

    public static string ReasonText(DetectionSampleDiscardReason reason) => reason switch
    {
        DetectionSampleDiscardReason.NotRunning => "未启动计时",
        DetectionSampleDiscardReason.NoUnlockableSnapshot => "未置为可解锁",
        DetectionSampleDiscardReason.ClockRollback => "时钟回退",
        DetectionSampleDiscardReason.TooShort => "耗时低于有效样本门槛",
        DetectionSampleDiscardReason.TooLong => "耗时超过有效样本上限",
        DetectionSampleDiscardReason.Cancelled => "周期已作废",
        _ => "未知原因"
    };

    /// <summary>从 state.json 恢复历史样本（代理重启时不丢失统计）；口径版本升级时可传空集合清空。</summary>
    public void Restore(IEnumerable<double> history, double lastSeconds)
    {
        _samples.Clear();
        foreach (var s in history)
            if (s >= MinSampleSeconds && s < MaxSampleSeconds) _samples.Add(s);
        while (_samples.Count > MaxSamples) _samples.RemoveAt(0);
        LastSeconds = lastSeconds >= MinSampleSeconds && lastSeconds < MaxSampleSeconds
            ? lastSeconds
            : (_samples.Count > 0 ? _samples[^1] : -1);
    }
}

public enum DetectionSampleDiscardReason
{
    None,
    NotRunning,
    NoUnlockableSnapshot,
    ClockRollback,
    TooShort,
    TooLong,
    Cancelled
}

/// <summary>
/// 与凭据提供程序 LoadPresence 放行条件严格对齐的纯判定，
/// 用于确定「已置为可通过鼠标或键盘操作解锁」的准确计时终点。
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
/// 原子检测过程的异常边沿判定（纯逻辑）：
/// 只要当前仍满足放行条件（unlockable=true），即使物理链路断开、处于宽限期或离场预警起始，
/// 已记录的起点与可解锁终点都保持不变，绝不重启计时；只有「可解锁」真正失效才必须重起整个原子过程。
/// 原子过程尚未到达可解锁时，设备突然下线/不在场、实测链路断开、离场预警起始同样重起。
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
/// 客户端读取 state.json 时的统计快照签名：只要本次耗时、样本条数、最新样本或进行中起点变化，
/// 就立即通知界面刷新，不再等待 500ms / 3s 的 UI 定时器轮询。
/// </summary>
public static class DetectionStatsView
{
    public readonly record struct Signature(double LastSeconds, int Count, double TailSeconds, long StartUnixMs, double LiveSeconds);

    public static Signature Of(double lastSeconds, IReadOnlyList<double> samples, long startUnixMs, double liveSeconds = 0) =>
        new(lastSeconds, samples.Count, samples.Count > 0 ? samples[^1] : -1, startUnixMs, liveSeconds);
}
