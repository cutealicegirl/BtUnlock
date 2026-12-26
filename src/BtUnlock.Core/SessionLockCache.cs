namespace BtUnlock.Core;

/// <summary>
/// 会话锁定状态缓存：避免每轮轮询枚举进程。
/// 仅在缓存过期或收到 WTS 会话事件失效时重新查询；查询失败保守返回「已锁定」。
/// </summary>
public sealed class SessionLockCache
{
    private readonly TimeSpan _ttl;
    private readonly Func<bool> _query;
    private DateTime _updatedAt = DateTime.MinValue;
    private bool _locked = true;

    public SessionLockCache(TimeSpan ttl, Func<bool> query)
    {
        _ttl = ttl;
        _query = query ?? throw new ArgumentNullException(nameof(query));
    }

    public bool IsLocked(DateTime now)
    {
        if (_updatedAt != DateTime.MinValue && now - _updatedAt < _ttl)
            return _locked;
        try { _locked = _query(); }
        catch { _locked = true; }
        _updatedAt = now;
        return _locked;
    }

    public void Invalidate() => _updatedAt = DateTime.MinValue;
}
