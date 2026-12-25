namespace BtUnlock.Core;

/// <summary>
/// 识别耗时统计（纯逻辑，使用单调毫秒时钟，便于单测）。
/// 口径：从开始检测（锁屏 / 手机离开 / 恢复检测 / 代理复位）到状态机判定 Present（可解锁）。
/// 仅后台权威代理写入 state.json，客户端只读展示、不自行计时，避免两套时钟造成数值不更新或错误。
/// </summary>
public sealed class DetectionStats
{
    public const double MaxSampleSeconds = 600;
    private const int MaxSamples = 30;
    private readonly List<double> _samples = new();
    private long _startTickMs;
    private bool _running;

    /// <summary>最近一次有效识别耗时（秒）；无样本时为 -1。</summary>
    public double LastSeconds { get; private set; } = -1;

    public IReadOnlyList<double> Samples => _samples;

    /// <summary>历史平均识别耗时（秒）；无样本时为 -1。</summary>
    public double AverageSeconds => _samples.Count == 0 ? -1 : _samples.Average();

    /// <summary>开始或重置一次检测计时。</summary>
    public void Start(long nowTickMs)
    {
        _startTickMs = nowTickMs;
        _running = true;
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

    /// <summary>完成一次识别并记录样本；超长或单调时钟回退视为异常并丢弃，返回是否接受。</summary>
    public bool Complete(long nowTickMs)
    {
        bool wasRunning = _running;
        long delta = nowTickMs - _startTickMs;
        _running = false;
        if (!wasRunning || delta < 0) return false;
        double sec = delta / 1000.0;
        if (sec >= MaxSampleSeconds) return false;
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
            if (s >= 0 && s < MaxSampleSeconds) _samples.Add(s);
        while (_samples.Count > MaxSamples) _samples.RemoveAt(0);
        LastSeconds = lastSeconds >= 0 && lastSeconds < MaxSampleSeconds
            ? lastSeconds
            : (_samples.Count > 0 ? _samples[^1] : -1);
    }
}
