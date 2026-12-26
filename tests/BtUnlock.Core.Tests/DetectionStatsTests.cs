using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

public class DetectionStatsTests
{
    [Fact]
    public void Complete_RecordsSampleAndAverage_AtUnlockableMoment()
    {
        var s = new DetectionStats();
        Assert.Equal(-1, s.LastSeconds);
        Assert.Equal(-1, s.AverageSeconds);
        Assert.Equal(0, s.LiveSeconds(10_000));

        s.Start(1_000);
        Assert.Equal(2.5, s.LiveSeconds(3_500), 3);
        s.MarkUnlockableSnapshot(3_500);
        Assert.Equal(2.5, s.LiveSeconds(20_000), 3); // 停留时间冻结，不累加
        Assert.True(s.Complete());
        Assert.Equal(2.5, s.LastSeconds, 3);
        Assert.Equal(2.5, s.AverageSeconds, 3);
        Assert.Equal(0, s.LiveSeconds(9_000)); // 完成后不再计时

        s.Start(10_000);
        s.MarkUnlockableSnapshot(14_000);
        Assert.True(s.Complete());
        Assert.Equal(4, s.LastSeconds, 3);
        Assert.Equal(3.25, s.AverageSeconds, 3);
        Assert.Equal(2, s.Samples.Count);
    }

    [Fact]
    public void Complete_RejectsOverlongAndNegativeSamples_WithoutClobberingLast()
    {
        var s = new DetectionStats();
        s.Start(0);
        s.MarkUnlockableSnapshot(1_200);
        Assert.True(s.Complete());
        Assert.Equal(1.2, s.LastSeconds, 3);

        // 超过上限（长期未复位/系统时钟跳变）：丢弃，不刷新上次耗时，也不污染平均值
        s.Start(100_000);
        Assert.Equal(DetectionStats.MaxSampleSeconds, s.LiveSeconds(900_000), 3);
        s.MarkUnlockableSnapshot(900_000);
        Assert.False(s.Complete());
        Assert.Equal(1.2, s.LastSeconds, 3);
        Assert.Single(s.Samples);

        // 终点早于起点（时钟回退）：同样拒绝
        s.Start(100_000);
        s.MarkUnlockableSnapshot(99_000);
        Assert.False(s.Complete());
        Assert.Equal(1.2, s.LastSeconds, 3);
    }

    [Fact]
    public void Complete_KeepsOnlyLastThirtySamples()
    {
        var s = new DetectionStats();
        for (int i = 0; i < 40; i++)
        {
            s.Start(i * 10_000);
            s.MarkUnlockableSnapshot(i * 10_000 + 2_000);
            Assert.True(s.Complete());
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
            s.MarkUnlockableSnapshot(i * 500 + 200);
            Assert.True(s.Complete());
        }
        Assert.Equal(3, s.Samples.Count);
        Assert.Equal(0.2, s.LastSeconds, 3);
    }

    [Fact]
    public void LockScreenCycle_DetectionAndRecognitionPhases_AndCancelDiscards()
    {
        var s = new DetectionStats();
        s.Start(1_000);
        Assert.True(s.Running);
        Assert.Equal(0, s.DetectionPhaseSeconds);

        s.MarkDeviceDetected(3_000);
        Assert.Equal(2.0, s.DetectionPhaseSeconds, 3);
        Assert.Equal(1.5, s.RecognitionPhaseSeconds(4_500), 3);

        // 置为可解锁：4.5 秒处，总耗时 3.5 秒
        s.MarkUnlockableSnapshot(4_500);
        Assert.True(s.Complete());
        Assert.Equal(3.5, s.LastSeconds, 3);
        Assert.False(s.Running);

        // 会话解锁 / 暂停 / 无线电关闭：作废本次计时，不产生样本
        s.Start(10_000);
        s.MarkDeviceDetected(11_000);
        s.Cancel();
        Assert.False(s.Running);
        Assert.False(s.Complete());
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
    public void DwellInUnlockableScreen_IsExcluded_AndAnomalyRestartsWholeProcess()
    {
        var s = new DetectionStats();
        s.Start(1_000);
        s.MarkDeviceDetected(2_000);
        s.MarkUnlockableSnapshot(2_500); // 1.5 秒到达可解锁，冻结终点
        Assert.Equal(1.5, s.LiveSeconds(2_500), 3);
        Assert.Equal(1.5, s.LiveSeconds(22_500), 3); // 停留 20 秒期间不累加
        Assert.Equal(-1, s.LastSeconds); // 未提交解锁进入桌面前不刷新「本次检测耗时」
        // 提交解锁进入桌面瞬间才落盘刷新本次耗时，且严格取冻结终点
        Assert.True(s.Complete());
        Assert.Equal(1.5, s.LastSeconds, 3);
        Assert.Single(s.Samples);

        // 可解锁界面停留期间发生异常：整体重起，从异常时刻重新起算
        s.Restart(22_500);
        Assert.Equal(1, s.RestartCount);
        Assert.Equal(0, s.LiveSeconds(22_500), 3);
        Assert.Equal(1.5, s.LastSeconds, 3); // 旧样本保留到新过程完成
        s.MarkDeviceDetected(23_000);
        s.MarkUnlockableSnapshot(23_200);
        Assert.True(s.Complete());
        Assert.Equal(0.7, s.LastSeconds, 3);
        Assert.Equal(2, s.Samples.Count);
    }

    [Fact]
    public void Complete_RejectsSampleWithoutUnlockableSnapshot()
    {
        var s = new DetectionStats();
        s.Start(10_000);
        s.MarkDeviceDetected(11_000);
        Assert.False(s.UnlockableSnapshotWritten);
        Assert.False(s.Complete());
        Assert.Equal(-1, s.LastSeconds);
        Assert.Empty(s.Samples);
    }

    [Fact]
    public void Complete_RecordsZeroMillisecondAndShortSamples_WhenSnapshotWritten()
    {
        var s = new DetectionStats();
        s.Start(10_000);
        s.MarkUnlockableSnapshot(10_000); // 0 毫秒：锁屏瞬间设备已在场
        Assert.True(s.Complete());
        Assert.Equal(0, s.LastSeconds, 3);
        s.Start(20_000);
        s.MarkUnlockableSnapshot(20_020); // 20 毫秒
        Assert.True(s.Complete());
        Assert.Equal(new[] { 0.0, 0.02 }, s.Samples);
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
        Assert.Equal(-1, s.LastSeconds);
        Assert.Empty(s.Samples);
        // 重启前时间戳的迟到标记不得污染新原子过程
        s.MarkDeviceDetected(4_900);
        s.MarkUnlockableSnapshot(4_900);
        Assert.False(s.DeviceDetected);
        Assert.False(s.UnlockableSnapshotWritten);

        // 最后一次完整原子过程：5.0s 起算 → 6.0s 检测到 → 6.1s 置为可解锁，计 1.1 秒
        s.MarkDeviceDetected(6_000);
        s.MarkUnlockableSnapshot(6_100);
        Assert.True(s.Complete());
        Assert.Equal(1.1, s.LastSeconds, 3);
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
        Assert.True(s.Complete()); // 0.25 秒
        Assert.Equal(0.25, s.LastSeconds, 3);

        // 放行后设备离线：重起新的原子过程，但旧样本保持到新过程完成前不被清除
        s.Restart(10_000);
        Assert.Equal(1, s.RestartCount);
        Assert.Equal(0.25, s.LastSeconds, 3);
        Assert.Single(s.Samples);
        Assert.Equal(0, s.LiveSeconds(10_000), 3);

        // 新过程未完成就解锁：作废，不把 0.25 秒误换成新过程的中间值
        s.Cancel();
        Assert.Equal(0.25, s.LastSeconds, 3);

        // 再次重起并完成：只记录最后一次原子过程的耗时
        s.Restart(20_000);
        s.MarkDeviceDetected(21_000);
        s.MarkUnlockableSnapshot(21_050);
        Assert.True(s.Complete());
        Assert.Equal(1.05, s.LastSeconds, 3);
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
        // 当前仍可解锁：无论链路丢失、离场预警起始或状态边沿，都不重启计时（宽限期保护）
        Assert.False(DetectionAnomaly.ShouldRestart(true, false, true, true, true, true, true));
        Assert.False(DetectionAnomaly.ShouldRestart(true, true, true, true, false, true, false));
        Assert.False(DetectionAnomaly.ShouldRestart(true, true, true, true, false, false, true));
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
        Assert.NotEqual(second, DetectionStatsView.Of(1.8, new[] { 2.4, 1.8 }, 0, 1.8));
    }
}
