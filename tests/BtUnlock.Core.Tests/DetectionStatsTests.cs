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
        s.MarkDeviceDetected(1_200);
        Assert.Equal(2.5, s.LiveSeconds(3_500), 3);
        s.MarkUnlockableSnapshot(3_500);
        Assert.Equal(2.5, s.LiveSeconds(20_000), 3); // 停留时间冻结，不累加
        Assert.True(s.Complete());
        Assert.Equal(2.5, s.LastSeconds, 3);
        Assert.Equal(2.5, s.AverageSeconds, 3);
        Assert.Equal(0, s.LiveSeconds(9_000)); // 完成后不再计时

        s.Start(10_000);
        s.MarkDeviceDetected(11_000);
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
        s.MarkDeviceDetected(200);
        s.MarkUnlockableSnapshot(1_200);
        Assert.True(s.Complete());
        Assert.Equal(1.2, s.LastSeconds, 3);

        // 超过上限（长期未复位/系统时钟跳变）：丢弃，不刷新上次耗时，也不污染平均值
        s.Start(100_000);
        s.MarkDeviceDetected(101_000);
        Assert.Equal(DetectionStats.MaxSampleSeconds, s.LiveSeconds(900_000), 3);
        s.MarkUnlockableSnapshot(900_000);
        Assert.False(s.Complete());
        Assert.Equal(DetectionSampleDiscardReason.TooLong, s.LastDiscardReason);
        Assert.Equal(1.2, s.LastSeconds, 3);
        Assert.Single(s.Samples);

        // 终点早于重连锚点（时钟回退）：MarkUnlockableSnapshot 拒绝该终点，等价于未确认可解锁
        s.Start(100_000);
        s.MarkDeviceDetected(101_000);
        s.MarkUnlockableSnapshot(99_000);
        Assert.False(s.Complete());
        Assert.Equal(DetectionSampleDiscardReason.NoUnlockableSnapshot, s.LastDiscardReason);
        Assert.Equal(1.2, s.LastSeconds, 3);
    }

    [Fact]
    public void Complete_KeepsOnlyLastThirtySamples()
    {
        var s = new DetectionStats();
        for (int i = 0; i < 40; i++)
        {
            s.Start(i * 10_000);
            s.MarkDeviceDetected(i * 10_000 + 100);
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
            s.MarkDeviceDetected(i * 500 + 50);
            s.MarkUnlockableSnapshot(i * 500 + 200);
            Assert.True(s.Complete());
        }
        Assert.Equal(3, s.Samples.Count);
        Assert.Equal(0.2, s.LastSeconds, 3);
    }

    [Fact]
    public void Departure_Reconnect_ConfirmPhases_AndCancelDiscards()
    {
        var s = new DetectionStats();
        s.Start(1_000);
        Assert.True(s.Running);
        Assert.Equal(0, s.DetectionPhaseSeconds);

        s.MarkDeviceDetected(3_000);
        Assert.Equal(2.0, s.DetectionPhaseSeconds, 3);
        Assert.Equal(1.5, s.RecognitionPhaseSeconds(4_500), 3);

        s.MarkUnlockableSnapshot(4_500);
        Assert.True(s.Complete());
        Assert.Equal(3.5, s.LastSeconds, 3);
        Assert.False(s.Running);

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
        Assert.Equal(-1, s.LastSeconds); // 未提交解锁进入桌面前不刷新样本
        Assert.True(s.Complete());
        Assert.Equal(1.5, s.LastSeconds, 3);
        Assert.Single(s.Samples);

        s.Restart(22_500);
        Assert.Equal(1, s.RestartCount);
        Assert.Equal(0, s.LiveSeconds(22_500), 3);
        Assert.Equal(1.5, s.LastSeconds, 3);
        s.MarkDeviceDetected(23_000);
        s.MarkUnlockableSnapshot(23_200);
        Assert.True(s.Complete());
        Assert.Equal(0.7, s.LastSeconds, 3);
        Assert.Equal(2, s.Samples.Count);
    }

    [Fact]
    public void MarkDeviceDetected_UsesDetectingRoundStart_ExcludesDepartureWait()
    {
        var s = new DetectionStats();
        s.Start(1_000); // 离场占位起点
        // 离场 37.5 秒后才开始新一轮检测，该轮耗时 1.5 秒发现设备
        s.MarkDeviceDetected(40_000, 38_500);
        Assert.Equal(38_500, s.StartTickMs);
        Assert.Equal(1.5, s.DetectionPhaseSeconds, 3);
        s.MarkUnlockableSnapshot(40_400);
        Assert.Equal(1.9, s.LiveSeconds(60_000), 3); // 终点冻结，停留时间不计
        Assert.True(s.Complete());
        Assert.Equal(1.9, s.LastSeconds, 3);

        // 非法检测轮起点（晚于发现时刻）不得覆盖起点
        s.Start(100_000);
        s.MarkDeviceDetected(101_000, 102_000);
        Assert.False(s.DeviceDetected);
        Assert.Equal(100_000, s.StartTickMs);
    }

    [Fact]
    public void Complete_RequiresFullDepartureReconnectConfirmChain()
    {
        var s = new DetectionStats();
        s.Start(10_000);
        Assert.False(s.Complete());
        Assert.Equal(DetectionSampleDiscardReason.NoReconnect, s.LastDiscardReason);

        s.Start(10_000);
        s.MarkDeviceDetected(11_000);
        Assert.False(s.UnlockableSnapshotWritten);
        Assert.False(s.Complete());
        Assert.Equal(DetectionSampleDiscardReason.NoUnlockableSnapshot, s.LastDiscardReason);
        Assert.Equal(-1, s.LastSeconds);
        Assert.Empty(s.Samples);

        // 终点早于起点：MarkUnlockableSnapshot 拒绝
        s.Start(20_000);
        s.MarkDeviceDetected(19_000);
        Assert.False(s.DeviceDetected);
        s.MarkDeviceDetected(20_500);
        s.MarkUnlockableSnapshot(20_000);
        Assert.False(s.UnlockableSnapshotWritten);

        // 完整链条：0 毫秒重连 + 确认也属合法结果
        s.Start(30_000);
        s.MarkDeviceDetected(30_000);
        s.MarkUnlockableSnapshot(30_000);
        Assert.True(s.Complete());
        Assert.Equal(0, s.LastSeconds, 3);
        s.Start(40_000);
        s.MarkDeviceDetected(40_000);
        s.MarkUnlockableSnapshot(40_020);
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

        s.Restart(10_000);
        Assert.Equal(1, s.RestartCount);
        Assert.Equal(0.25, s.LastSeconds, 3);
        Assert.Single(s.Samples);
        Assert.Equal(0, s.LiveSeconds(10_000), 3);

        s.Cancel();
        Assert.Equal(0.25, s.LastSeconds, 3);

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
        Assert.False(DetectionAnomaly.ShouldRestart(true, false, false, false, false, false, false));
        Assert.False(DetectionAnomaly.ShouldRestart(true, false, false, false, true, false, false));
        Assert.True(DetectionAnomaly.ShouldRestart(true, true, false, true, true, true, true));
        Assert.True(DetectionAnomaly.ShouldRestart(true, false, false, true, true, false, false));
        Assert.True(DetectionAnomaly.ShouldRestart(true, false, false, true, false, true, false));
        Assert.True(DetectionAnomaly.ShouldRestart(true, false, false, true, false, false, true));
        Assert.False(DetectionAnomaly.ShouldRestart(true, false, true, false, false, false, false));
        Assert.False(DetectionAnomaly.ShouldRestart(true, false, true, true, true, true, true));
        Assert.False(DetectionAnomaly.ShouldRestart(true, true, true, true, false, true, false));
        Assert.False(DetectionAnomaly.ShouldRestart(true, true, true, true, false, false, true));
        Assert.False(DetectionAnomaly.ShouldRestart(false, true, false, true, true, true, true));
    }

    [Fact]
    public void StatsSignature_ChangesImmediatelyOnNewSampleOrUnlockTime()
    {
        var empty = DetectionStatsView.Of(-1, Array.Empty<double>(), 0);
        Assert.Equal(empty, DetectionStatsView.Of(-1, Array.Empty<double>(), 0));
        Assert.NotEqual(empty, DetectionStatsView.Of(-1, Array.Empty<double>(), 12345));

        var first = DetectionStatsView.Of(2.4, new[] { 2.4 }, 0, 0, 1_700_000_000_000);
        Assert.NotEqual(empty, first);
        var second = DetectionStatsView.Of(1.8, new[] { 2.4, 1.8 }, 0, 0, 1_700_000_000_000);
        Assert.NotEqual(first, second);
        Assert.Equal(second, DetectionStatsView.Of(1.8, new[] { 2.4, 1.8 }, 0, 0, 1_700_000_000_000));
        Assert.NotEqual(second, DetectionStatsView.Of(1.8, new[] { 2.4, 1.8 }, 0, 1.8, 1_700_000_000_000));
        Assert.NotEqual(second, DetectionStatsView.Of(1.8, new[] { 2.4, 1.8 }, 0, 0, 1_700_000_001_000));
    }
}
