using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

public class DetectionStatsTests
{
    [Fact]
    public void Complete_RecordsSampleAndAverage()
    {
        var s = new DetectionStats();
        Assert.Equal(-1, s.LastSeconds);
        Assert.Equal(-1, s.AverageSeconds);
        Assert.Equal(0, s.LiveSeconds(10_000));

        s.Start(1_000);
        Assert.Equal(2.5, s.LiveSeconds(3_500), 3);
        Assert.True(s.Complete(3_500)); // 2.5 秒
        Assert.Equal(2.5, s.LastSeconds, 3);
        Assert.Equal(2.5, s.AverageSeconds, 3);
        Assert.Equal(0, s.LiveSeconds(9_000)); // 完成后不再计时

        s.Start(10_000);
        Assert.True(s.Complete(14_000)); // 4 秒
        Assert.Equal(4, s.LastSeconds, 3);
        Assert.Equal(3.25, s.AverageSeconds, 3);
        Assert.Equal(2, s.Samples.Count);
    }

    [Fact]
    public void Complete_RejectsOverlongAndNegativeSamples_WithoutClobberingLast()
    {
        var s = new DetectionStats();
        s.Start(0);
        Assert.True(s.Complete(1_200)); // 1.2 秒
        Assert.Equal(1.2, s.LastSeconds, 3);

        // 超过上限（长期未复位/系统时钟跳变）：丢弃，不刷新上次耗时，也不污染平均值
        s.Start(100_000);
        Assert.Equal(DetectionStats.MaxSampleSeconds, s.LiveSeconds(900_000), 3);
        Assert.False(s.Complete(900_000));
        Assert.Equal(1.2, s.LastSeconds, 3);
        Assert.Single(s.Samples);

        // 单调时钟回退：同样拒绝，且不刷新上次耗时
        s.Start(100_000);
        Assert.False(s.Complete(99_000));
        Assert.Equal(1.2, s.LastSeconds, 3);
    }

    [Fact]
    public void Complete_KeepsOnlyLastThirtySamples()
    {
        var s = new DetectionStats();
        for (int i = 0; i < 40; i++)
        {
            s.Start(i * 10_000);
            Assert.True(s.Complete(i * 10_000 + 2_000));
        }
        Assert.Equal(30, s.Samples.Count);
        Assert.Equal(2, s.AverageSeconds, 3);
        Assert.Equal(2, s.LastSeconds, 3);
    }

    [Fact]
    public void Restore_LoadsHistoryAndFallsBackToLastSample()
    {
        var s = new DetectionStats();
        s.Restore(new[] { 1.0, 2.0, 999.0, -5.0 }, 2.0);
        Assert.Equal(2, s.Samples.Count);
        Assert.Equal(1.5, s.AverageSeconds, 3);
        Assert.Equal(2.0, s.LastSeconds, 3);

        var empty = new DetectionStats();
        empty.Restore(Array.Empty<double>(), -1);
        Assert.Equal(-1, empty.LastSeconds);
        Assert.Equal(-1, empty.AverageSeconds);
    }

    [Fact]
    public void Complete_NoDebounceDropForRapidConsecutiveCycles()
    {
        var s = new DetectionStats();
        for (int i = 0; i < 3; i++)
        {
            s.Start(i * 500);
            Assert.True(s.Complete(i * 500 + 200));
        }
        Assert.Equal(3, s.Samples.Count);
        Assert.Equal(0.2, s.LastSeconds, 3);
    }
}
