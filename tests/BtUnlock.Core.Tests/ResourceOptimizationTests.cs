using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

public class ConfigChangeDetectorTests
{
    [Fact]
    public void FirstCheckAlwaysReloads()
    {
        var d = new ConfigChangeDetector();
        Assert.False(d.HasSnapshot);
        Assert.True(d.ShouldReload(1000, 42));
        d.Mark(1000, 42);
        Assert.True(d.HasSnapshot);
    }

    [Fact]
    public void UnchangedStatsSkipReload()
    {
        var d = new ConfigChangeDetector();
        d.Mark(1000, 42);
        Assert.False(d.ShouldReload(1000, 42));
        Assert.False(d.ShouldReload(1000, 42));
    }

    [Fact]
    public void TimestampOrLengthChangeForcesReload()
    {
        var d = new ConfigChangeDetector();
        d.Mark(1000, 42);
        Assert.True(d.ShouldReload(1001, 42));
        d.Mark(1001, 42);
        Assert.True(d.ShouldReload(1001, 43));
    }

    [Fact]
    public void InvalidateForcesReload()
    {
        var d = new ConfigChangeDetector();
        d.Mark(1000, 42);
        d.Invalidate();
        Assert.False(d.HasSnapshot);
        Assert.True(d.ShouldReload(1000, 42));
    }
}

public class SessionLockCacheTests
{
    [Fact]
    public void QueryOnlyOnceWithinTtl()
    {
        int calls = 0;
        var cache = new SessionLockCache(TimeSpan.FromSeconds(1), () => { calls++; return false; });
        var t0 = new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(cache.IsLocked(t0));
        Assert.False(cache.IsLocked(t0.AddMilliseconds(200)));
        Assert.False(cache.IsLocked(t0.AddMilliseconds(900)));
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ExpiresAfterTtlAndInvalidateForcesRefresh()
    {
        int calls = 0;
        bool locked = false;
        var cache = new SessionLockCache(TimeSpan.FromSeconds(1), () => { calls++; return locked; });
        var t0 = new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);
        Assert.False(cache.IsLocked(t0));
        locked = true;
        Assert.True(cache.IsLocked(t0.AddSeconds(1)));
        locked = false;
        cache.Invalidate();
        Assert.False(cache.IsLocked(t0.AddSeconds(1).AddMilliseconds(50)));
        Assert.Equal(3, calls);
    }

    [Fact]
    public void QueryExceptionFailsClosed()
    {
        var cache = new SessionLockCache(TimeSpan.FromSeconds(1), () => throw new InvalidOperationException());
        Assert.True(cache.IsLocked(DateTime.UtcNow));
    }

    [Fact]
    public void ShortThreeSecondLockCycleIsNotMissedBy200MsCache()
    {
        // 锁屏 3 秒、解锁于第 6 秒：200ms 缓存 + 250ms 边沿检查必须在 250ms 内捕获锁屏起点，
        // 否则短周期会在代理察觉前结束、识别计时样本整个丢失。
        bool locked = false;
        var cache = new SessionLockCache(TimeSpan.FromMilliseconds(200), () => locked);
        var t0 = new DateTime(2026, 12, 26, 0, 0, 0, DateTimeKind.Utc);
        int detectedAtMs = -1;
        for (int ms = 0; ms <= 6000; ms += 250)
        {
            if (ms == 3000) locked = true;
            if (ms == 6000) locked = false;
            if (cache.IsLocked(t0.AddMilliseconds(ms)) && detectedAtMs < 0) detectedAtMs = ms;
        }
        Assert.InRange(detectedAtMs, 3000, 3250);
    }
}

public class PollingIntervalPolicyTests
{
    [Fact]
    public void LockScreenAndDepartureKeepFastInterval()
    {
        int fast = PollingIntervalPolicy.NextInterval(200, 300, true, true, false, false, true);
        int departing = PollingIntervalPolicy.NextInterval(200, 300, false, false, true, false, false);
        int reconnecting = PollingIntervalPolicy.NextInterval(200, 300, false, true, false, true, false);
        Assert.Equal(200, fast);
        Assert.Equal(200, departing);
        Assert.Equal(200, reconnecting);
    }

    [Fact]
    public void StablePresentRelaxesButRemainsBounded()
    {
        int relaxed = PollingIntervalPolicy.NextInterval(200, 300, false, true, false, false, true);
        Assert.Equal(900, relaxed);
        Assert.True(relaxed <= PollingIntervalPolicy.MaxStablePresentMs);
    }

    [Fact]
    public void UnstablePresentKeepsFastInterval()
    {
        Assert.Equal(200, PollingIntervalPolicy.NextInterval(200, 300, false, true, false, false, false));
    }
}

public class ImageDecodePolicyTests
{
    [Fact]
    public void DownscalesLargeImageToDisplaySize()
    {
        var (w, h) = ImageDecodePolicy.DecodeSize(3840, 2160, 1280, 720);
        Assert.Equal((1280, 720), (w, h));
    }

    [Fact]
    public void KeepsSmallImageUnchanged()
    {
        var (w, h) = ImageDecodePolicy.DecodeSize(800, 600, 1280, 720);
        Assert.Equal((800, 600), (w, h));
    }

    [Fact]
    public void PreservesAspectRatio()
    {
        var (w, h) = ImageDecodePolicy.DecodeSize(4000, 1000, 1200, 800);
        Assert.Equal(4, (double)w / h);
        Assert.True(w <= 1200 && h <= 800);
    }
}

public class WtsSessionLockTests
{
    [Fact]
    public void UnlockFlagMeansUnlocked()
    {
        Assert.False(WtsSessionLock.IsLocked(WtsSessionLock.Unlock));
    }

    [Theory]
    [InlineData(WtsSessionLock.Lock)]
    [InlineData(WtsSessionLock.Unknown)]
    [InlineData(2)]
    [InlineData(-99)]
    public void EverythingElseFailsClosedAsLocked(int flags)
    {
        Assert.True(WtsSessionLock.IsLocked(flags));
    }
}
