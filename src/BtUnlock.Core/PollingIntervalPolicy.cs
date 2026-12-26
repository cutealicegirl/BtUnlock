namespace BtUnlock.Core;

/// <summary>
/// 轮询间隔策略：在场且稳定时降频；锁屏识别、离场确认、未在场与重连阶段保持快速轮询。
/// 不改变任何状态机判定与锁屏时序。
/// </summary>
public static class PollingIntervalPolicy
{
    public const int StablePresentMultiplier = 3;
    public const int MaxStablePresentMs = 1500;

    public static int NextInterval(
        int fastPollMs,
        int slowPollMs,
        bool workstationLocked,
        bool present,
        bool departureWarning,
        bool reconnecting,
        bool stablePresent)
    {
        int fast = Math.Max(150, fastPollMs);
        int slow = Math.Max(150, slowPollMs);
        // 锁屏识别、离场 7+2 秒确认阶段、重连确认与未在场：维持原速，绝不放宽
        if (workstationLocked || departureWarning || reconnecting || !present)
            return fast;
        if (!stablePresent)
            return fast;
        int relaxed = Math.Max(slow, slow * StablePresentMultiplier);
        return Math.Min(relaxed, MaxStablePresentMs);
    }
}
