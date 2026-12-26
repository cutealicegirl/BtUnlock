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
            true, present ? "Present" : "Absent", mac, enabled, radioOk, connected,
            signalAt, now, requireConnectedLink: true);
        Assert.Equal(expected, ready);
    }

    [Fact]
    public void UnlockablePresence_ConnectedNotRequiredWhenPolicyDisabled()
    {
        Assert.True(UnlockablePresence.IsReady(true, "Present", "AA:BB:CC:DD:EE:FF",
            true, true, false, 100, 104, requireConnectedLink: false));
    }

    [Fact]
    public void UnlockablePresence_NeverReadyOnDesktopEvenWhenEveryOtherGatePasses()
    {
        Assert.False(UnlockablePresence.IsReady(false, "Present", "AA:BB:CC:DD:EE:FF",
            true, true, true, 100, 104, requireConnectedLink: true));
        Assert.True(UnlockablePresence.IsReady(true, "Present", "AA:BB:CC:DD:EE:FF",
            true, true, true, 100, 104, requireConnectedLink: true));
    }

    [Fact]
    public void CpReadyWindow_PreventsZeroSecondSampleWhenDeviceAlreadyConnected()
    {
        var s = new DetectionStats();
        // 进入锁屏与写出放行快照发生在同一轮轮询（手机锁屏前已连接）
        s.Start(1_000);
        s.MarkDeviceDetected(1_005);
        s.MarkUnlockableSnapshot(1_010);
        Assert.True(s.UnlockableSnapshotWritten);
        Assert.Equal(1_410, s.CpReadyTickMs);
        Assert.False(s.IsCpReady(1_200));
        // 即使过早调用 Complete，终点也被钳制到「快照写出 + 400ms」，不会记出 0.0 秒
        Assert.True(s.Complete(1_200));
        Assert.Equal(0.41, s.LastSeconds, 3);
        Assert.False(s.UnlockableSnapshotWritten);
        Assert.False(s.Running);
    }

    [Fact]
    public void Complete_ClampsToCpReadyWindow_WhenEarlyUnlockHappens()
    {
        var s = new DetectionStats();
        s.Start(1_000);
        s.MarkDeviceDetected(3_000);
        s.MarkUnlockableSnapshot(3_050);
        // 会话在 CP 复检窗口内即已解锁：从锁屏起点 1.0s 到保证可解锁 3.45s，计 2.45 秒
        Assert.True(s.Complete(3_100));
        Assert.Equal(2.45, s.LastSeconds, 3);
    }

    [Fact]
    public void ResetUnlockableSnapshot_OnSignalLoss_RestartsCpWindow()
    {
        var s = new DetectionStats();
        s.Start(1_000);
        s.MarkUnlockableSnapshot(1_100);
        s.ResetUnlockableSnapshot();
        Assert.False(s.UnlockableSnapshotWritten);
        Assert.Equal(0, s.CpReadyTickMs);
        s.MarkUnlockableSnapshot(5_000);
        Assert.Equal(5_400, s.CpReadyTickMs);
        Assert.False(s.IsCpReady(3_000));
        Assert.True(s.Complete(5_400));
        Assert.Equal(4.4, s.LastSeconds, 3);
    }

    [Fact]
    public void Complete_RejectsZeroMillisecondAndSubThresholdSamples()
    {
        var s = new DetectionStats();
        s.Start(10_000);
        Assert.False(s.Complete(10_000)); // 0 毫秒
        Assert.Equal(-1, s.LastSeconds);
        s.Start(20_000);
        Assert.False(s.Complete(20_020)); // 20 毫秒，低于有效样本门槛
        Assert.Empty(s.Samples);
    }

    [Fact]
    public void CpReadyEdge_IsExact_AndEnablesImmediateSampling()
    {
        var s = new DetectionStats();
        s.Start(1_000);
        s.MarkUnlockableSnapshot(3_200);
        Assert.Equal(3_600, s.CpReadyTickMs);
        Assert.False(s.IsCpReady(3_599));
        Assert.True(s.IsCpReady(3_600));
        Assert.True(s.Complete(3_600));
        Assert.Equal(2.6, s.LastSeconds, 3);
    }

    [Fact]
    public void Restart_AtomicProcessDiscardsPartialProgressAndMeasuresOnlyFinalCycle()
    {
        var s = new DetectionStats();
        s.Start(1_000);
        s.MarkDeviceDetected(2_000);
        s.MarkUnlockableSnapshot(2_500);
        Assert.True(s.DeviceDetected);
        Assert.True(s.UnlockableSnapshotWritten);
        Assert.Equal(1.5, s.LiveSeconds(2_500), 3);

        // 设备中途下线：整个原子过程作废，从当前时刻重新起算，不写样本
        s.Restart(5_000);
        Assert.Equal(1, s.RestartCount);
        Assert.True(s.Running);
        Assert.Equal(0, s.LiveSeconds(5_000), 3);
        Assert.False(s.DeviceDetected);
        Assert.Equal(0, s.DetectionPhaseSeconds, 3);
        Assert.False(s.UnlockableSnapshotWritten);
        Assert.Equal(0, s.CpReadyTickMs);
        Assert.Equal(-1, s.LastSeconds);
        Assert.Empty(s.Samples);
        // 重启前时间戳的迟到标记不得污染新原子过程
        s.MarkDeviceDetected(4_900);
        s.MarkUnlockableSnapshot(4_900);
        Assert.False(s.DeviceDetected);
        Assert.False(s.UnlockableSnapshotWritten);

        // 最后一次完整原子过程：5.0s 起算 → 6.0s 检测到 → 6.1s 放行 → 6.5s CP 可提交，计 1.5 秒
        s.MarkDeviceDetected(6_000);
        s.MarkUnlockableSnapshot(6_100);
        Assert.True(s.Complete(6_500));
        Assert.Equal(1.5, s.LastSeconds, 3);
        Assert.Single(s.Samples);
        Assert.False(s.Running);
    }

    [Fact]
    public void Restart_AfterCompletedCycle_KeepsOldSampleUntilFinalCycleCompletes()
    {
        var s = new DetectionStats();
        s.Start(1_000);
        s.MarkDeviceDetected(1_200);
        s.MarkUnlockableSnapshot(1_250);
        Assert.True(s.Complete(1_650)); // 0.65 秒
        Assert.Equal(0.65, s.LastSeconds, 3);

        // 放行后设备离线：重起新的原子过程，但旧样本保持到新过程完成前不被清除
        s.Restart(10_000);
        Assert.Equal(1, s.RestartCount);
        Assert.Equal(0.65, s.LastSeconds, 3);
        Assert.Single(s.Samples);
        Assert.Equal(0, s.LiveSeconds(10_000), 3);

        // 新过程未完成就解锁：作废，不把 0.65 秒误换成新过程的中间值
        s.Cancel();
        Assert.Equal(0.65, s.LastSeconds, 3);

        // 再次重起并完成：只记录最后一次原子过程的耗时
        s.Restart(20_000);
        s.MarkDeviceDetected(21_000);
        s.MarkUnlockableSnapshot(21_050);
        Assert.True(s.Complete(21_450)); // 1.45 秒
        Assert.Equal(1.45, s.LastSeconds, 3);
        Assert.Equal(2, s.Samples.Count);
    }

    [Fact]
    public void DetectionAnomaly_RestartsOnlyOnHealthToFailureEdges()
    {
        // 锁屏起设备一直不在场：不放宽/不反复归零，等待阶段保留锁屏起点
        Assert.False(DetectionAnomaly.ShouldRestart(true, false, false, false, false, false, false));
        Assert.False(DetectionAnomaly.ShouldRestart(true, false, false, false, true, false, false));
        // 设备突然下线：放行条件失效 / Present→Absent / 链路断开 / 离场预警起始
        Assert.True(DetectionAnomaly.ShouldRestart(true, true, false, true, true, true, true));
        Assert.True(DetectionAnomaly.ShouldRestart(true, false, false, true, true, false, false));
        Assert.True(DetectionAnomaly.ShouldRestart(true, false, false, true, false, true, false));
        Assert.True(DetectionAnomaly.ShouldRestart(true, false, false, true, false, false, true));
        // 放行条件恢复有效的边沿不是异常
        Assert.False(DetectionAnomaly.ShouldRestart(true, false, true, false, false, false, false));
        // 无锁屏周期时无需重启
        Assert.False(DetectionAnomaly.ShouldRestart(false, true, false, true, true, true, true));
    }

    [Fact]
    public void StatsSignature_ChangesImmediatelyOnNewSampleOrStart()
    {
        var empty = DetectionStatsView.Of(-1, Array.Empty<double>(), 0);
        var same = DetectionStatsView.Of(-1, Array.Empty<double>(), 0);
        Assert.Equal(empty, same);

        var started = DetectionStatsView.Of(-1, Array.Empty<double>(), 12345);
        Assert.NotEqual(empty, started);

        var first = DetectionStatsView.Of(2.4, new[] { 2.4 }, 0);
        Assert.NotEqual(empty, first);
        var second = DetectionStatsView.Of(1.8, new[] { 2.4, 1.8 }, 0);
        Assert.NotEqual(first, second);
        Assert.Equal(second, DetectionStatsView.Of(1.8, new[] { 2.4, 1.8 }, 0));
    }
}
