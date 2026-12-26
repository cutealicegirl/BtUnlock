namespace BtUnlock.Core;

/// <summary>
/// 基于文件时间戳与长度的轻量变更检测：命中未变化时跳过文件读取与 JSON 解析；
/// 状态失效或读取失败时返回「需要重新解析」，调用方必须按 fail-closed 处理。
/// </summary>
public sealed class ConfigChangeDetector
{
    private long _lastTicks;
    private long _lastLength;
    private bool _hasSnapshot;

    public bool HasSnapshot => _hasSnapshot;

    /// <summary>判断文件相对上次成功快照是否变化；无快照时视为变化。</summary>
    public bool ShouldReload(long lastWriteUtcTicks, long length)
    {
        if (!_hasSnapshot) return true;
        return lastWriteUtcTicks != _lastTicks || length != _lastLength;
    }

    public void Mark(long lastWriteUtcTicks, long length)
    {
        _lastTicks = lastWriteUtcTicks;
        _lastLength = length;
        _hasSnapshot = true;
    }

    public void Invalidate() => _hasSnapshot = false;
}
