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

    [Fact]
    public void LockScreenCycle_DetectionAndRecognitionPhases_AndCancelDiscards()
    {
        var s = new DetectionStats();
        // 进入锁屏界面开始检测
        s.Start(1_000);
        Assert.True(s.Running);
        Assert.Equal(0, s.DetectionPhaseSeconds);

        // 检测到授权设备：2.0 秒处
        s.MarkDeviceDetected(3_000);
        Assert.Equal(2.0, s.DetectionPhaseSeconds, 3);
        Assert.Equal(1.5, s.RecognitionPhaseSeconds(4_500), 3);

        // 置为可解锁：4.5 秒处，总耗时 3.5 秒
        Assert.True(s.Complete(4_500));
        Assert.Equal(3.5, s.LastSeconds, 3);
        Assert.False(s.Running);

        // 会话解锁 / 暂停 / 无线电关闭：作废本次计时，不产生样本
        s.Start(10_000);
        s.MarkDeviceDetected(11_000);
        s.Cancel();
        Assert.False(s.Running);
        Assert.False(s.Complete(12_000));
        Assert.Equal(3.5, s.LastSeconds, 3);
        Assert.Single(s.Samples);
    }

    [Theory]
    [InlineData(true, "AA:BB:CC:DD:EE:FF", true, true, true, 100, 104, true)]
    [InlineData(false, "AA:BB:CC:DD:EE:FF", true, true, true, 100, 104, false)] // 快照非 Present
    [InlineData(true, "", true, true, true, 100, 104, false)]                    // MAC 为空
    [InlineData(true, "AA:BB:CC:DD:EE:FF", false, true, true, 100, 104, false)]  // Enabled=false
    [InlineData(true, "AA:BB:CC:DD:EE:FF", true, false, true, 100, 104, false)]  // RadioOk=false
    [InlineData(true, "AA:BB:CC:DD:EE:FF", true, true, false, 100, 104, false)]  // RequireConnectedLink 下未连通
    [InlineData(true, "AA:BB:CC:DD:EE:FF", true, true, true, 100, 109, false)]   // SignalAt 超过 8 秒
    [InlineData(true, "AA:BB:CC:DD:EE:FF", true, true, true, 0, 104, false)]     // 无 SignalAt
    [InlineData(true, "AA:BB:CC:DD:EE:FF", true, true, true, 130, 104, true)]    // 轻微时钟偏差（CP 容忍 -30 秒）
    public void UnlockablePresence_MatchesCredentialProviderGate(
        bool present, string mac, bool enabled, bool radioOk, bool connected,
        long signalAt, long now, bool expected)
    {
        bool ready = UnlockablePresence.IsReady(
            present ? "Present" : "Absent", mac, enabled, radioOk, connected,
            signalAt, now, requireConnectedLink: true);
        Assert.Equal(expected, ready);
    }

    [Fact]
    public void UnlockablePresence_ConnectedNotRequiredWhenPolicyDisabled()
    {
        Assert.True(UnlockablePresence.IsReady("Present", "AA:BB:CC:DD:EE:FF",
            true, true, false, 100, 104, requireConnectedLink: false));
    }
}
