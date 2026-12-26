namespace BtUnlock.Core;

/// <summary>
/// 识别耗时统计（纯逻辑，使用单调毫秒时钟，便于单测）。
/// 统计口径是一次不可中断的原子过程：锁定后进入锁屏界面（或异常后重启）→ 开始检测 → 检测到授权设备
/// → 将放行快照置为可通过鼠标/键盘提交解锁为止的总耗时。
/// 原子过程只存在于锁屏 / 登录界面：桌面常驻阶段既不置为「可解锁」，也不启动/重启/完成原子计时，
/// 更不产生样本；解锁进入桌面时立即作废未完成的周期（放行快照已生效则补记该最后一次样本）。
/// 原子过程中一旦出现任何异常（设备突然下线/不在场、链路丢失、放行失效、检测抛异常），
/// 已累计的起点与分段全部作废，必须从当前时刻重新起算一次完整原子过程，不写样本；
/// 最终计入「上次 / 平均」的是点击提交进入桌面前最后一次完整原子过程的耗时。
/// 终点必须覆盖 CP worker 的 400ms 复检周期，避免同轮轮询写出快照即记为 0 秒。
/// 仅后台权威代理计时并写入 state.json，客户端只读展示，避免两套时钟造成数值不更新或错误。
/// </summary>
public sealed class DetectionStats
{
    public const double MaxSampleSeconds = 600;
    public const int MaxSignalAgeSec = 8;
    /// <summary>CP worker 复检周期（400ms）：放行快照写出后至多再等一个周期，锁屏界面才必然可提交解锁。</summary>
    public const int CpRefreshMs = 400;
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

    /// <summary>是否已经写出满足 CP 放行条件的快照；写出后需再等一个 CP 复检周期才到达计时终点。</summary>
    public bool UnlockableSnapshotWritten => _unlockableTickMs != 0;

    /// <summary>CP 必然已读到放行快照的单调时刻（毫秒）。</summary>
    public long CpReadyTickMs => _unlockableTickMs == 0 ? 0 : _unlockableTickMs + CpRefreshMs;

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

    /// <summary>放行快照失效：取消尚未完成的 CP 确认窗口，待下次放行重新起算。</summary>
    public void ResetUnlockableSnapshot() => _unlockableTickMs = 0;

    /// <summary>
    /// 原子过程异常中止后的唯一复位入口：从当前时刻重新起算，清空起点、检测/识别分段与放行锚点，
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

    /// <summary>CP 复检周期已过，锁屏界面此刻必然可提交解锁。</summary>
    public bool IsCpReady(long nowTickMs) =>
        _running && _unlockableTickMs != 0 && nowTickMs >= CpReadyTickMs;

    /// <summary>作废本次计时（会话已解锁 / 检测暂停 / 蓝牙关闭），不写入样本。</summary>
    public void Cancel()
    {
        _running = false;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
    }

    public void Stop() => _running = false;

    /// <summary>实时检测耗时（秒）；无进行中检测返回 0，超过上限按上限截断。</summary>
    public double LiveSeconds(long nowTickMs)
    {
        if (!_running) return 0;
        var sec = (nowTickMs - _startTickMs) / 1000.0;
        if (sec < 0) return 0;
        return Math.Min(sec, MaxSampleSeconds);
    }

    /// <summary>从开始检测到检测到设备的耗时（秒）；尚未检测到设备时为 0。</summary>
    public double DetectionPhaseSeconds => _deviceTickMs == 0 ? 0 : Math.Max(0, (_deviceTickMs - _startTickMs) / 1000.0);

    /// <summary>从检测到设备到置为可解锁的耗时（秒）；尚未检测到设备时为 0。</summary>
    public double RecognitionPhaseSeconds(long nowTickMs) =>
        _deviceTickMs == 0 ? 0 : Math.Max(0, (nowTickMs - _deviceTickMs) / 1000.0);

    /// <summary>
    /// 完成一次识别并记录样本。已写出放行快照时终点不早于 CpReadyTickMs；
    /// 过短（含 0 毫秒）、超长或单调时钟回退的异常样本一律丢弃，返回是否接受。
    /// </summary>
    public bool Complete(long nowTickMs)
    {
        bool wasRunning = _running;
        long endTick = _unlockableTickMs != 0 ? Math.Max(nowTickMs, CpReadyTickMs) : nowTickMs;
        long delta = endTick - _startTickMs;
        _running = false;
        _deviceTickMs = 0;
        _unlockableTickMs = 0;
        if (!wasRunning || delta <= 0) return false;
        double sec = delta / 1000.0;
        if (sec < MinSampleSeconds || sec >= MaxSampleSeconds) return false;
        LastSeconds = sec;
        _samples.Add(sec);
        while (_samples.Count > MaxSamples) _samples.RemoveAt(0);
        return true;
    }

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
/// 原子检测过程的异常边沿判定（纯逻辑）：设备突然下线/不在场、实测链路断开、
/// 离场预警起始或放行条件由有效转为失效时，必须废弃已有起点并重起整个原子过程。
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
        if (wasUnlockable && !unlockable) return true;
        return (stateWasPresent && stateIsAbsent) || hardLinkLost || departureWarningStarted;
    }
}

/// <summary>
/// 客户端读取 state.json 时的统计快照签名：只要上次耗时、样本条数、最新样本或进行中起点变化，
/// 就立即通知界面刷新，不再等待 500ms / 3s 的 UI 定时器轮询。
/// </summary>
public static class DetectionStatsView
{
    public readonly record struct Signature(double LastSeconds, int Count, double TailSeconds, long StartUnixMs);

    public static Signature Of(double lastSeconds, IReadOnlyList<double> samples, long startUnixMs) =>
        new(lastSeconds, samples.Count, samples.Count > 0 ? samples[^1] : -1, startUnixMs);
}
