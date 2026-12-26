namespace BtUnlock.Core;

/// <summary>
/// WTSSessionInfoEx.SessionFlags 的纯解释：只有明确 UNLOCK 才视为未锁屏，
/// LOCK / UNKNOWN / 其它值一律 fail-closed 按已锁定处理，绝不放宽锁屏条件。
/// </summary>
public static class WtsSessionLock
{
    public const int Unknown = -1;
    public const int Lock = 0;
    public const int Unlock = 1;

    public static bool IsLocked(int sessionFlags) => sessionFlags != Unlock;
}
