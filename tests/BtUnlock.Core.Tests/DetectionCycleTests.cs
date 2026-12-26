using System.Text.Json;
using System.Text.RegularExpressions;
using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

/// <summary>模拟 state.json 中历时检测相关字段，字段名与 AgentState 一致。</summary>
public sealed class DetectionCycleStateSnapshot : IDetectionCycleState
{
    public double LastDetectionSeconds { get; set; } = -1;
    public List<double> DetectionDurations { get; set; } = new();
    public long DetectionStartUnixMs { get; set; }
    public double DetectionLiveSeconds { get; set; }
    public bool LockScreenUnlockable { get; set; }
    public long LastUnlockUnixMs { get; set; }

    /// <summary>模拟客户端从 state.json 重新读取（含 ConfigChangeDetector 时间戳/长度签名）。</summary>
    public DetectionCycleStateSnapshot Reload() =>
        JsonSerializer.Deserialize<DetectionCycleStateSnapshot>(JsonSerializer.Serialize(this))!;
}

public class DetectionCycleTests
{
    private sealed class Clock
    {
        public long Tick = 100_000;
        public long UnixMs = 1_700_000_000_000;
        public DateTime Now => DateTimeOffset.FromUnixTimeMilliseconds(UnixMs).UtcDateTime;
        public void Advance(double seconds)
        {
            long ms = (long)(seconds * 1000);
            Tick += ms;
            UnixMs += ms;
        }
    }

    private static (DetectionCycleCoordinator Cycle, DetectionCycleStateSnapshot State, List<DetectionCycleLog> Logs, Clock Clock)
        Create(double last = -1, IEnumerable<double>? history = null)
    {
        var clock = new Clock();
        var state = new DetectionCycleStateSnapshot
        {
            LastDetectionSeconds = last,
            DetectionDurations = history?.ToList() ?? new List<double>()
        };
        var logs = new List<DetectionCycleLog>();
        var cycle = new DetectionCycleCoordinator(state,
            onStateSaved: _ => { },
            tickMs: () => clock.Tick,
            unixMs: () => clock.UnixMs);
        return (cycle, state, logs, clock);
    }

    private static void Record(List<DetectionCycleLog> logs, DetectionCycleLog? entry)
    {
        if (entry != null) logs.Add(entry);
    }

    /// <summary>模拟桌面离场边沿：Present → Absent，开启新的「离场 → 重连 → 可解锁」原子段。</summary>
    private static DetectionCyclePollResult Depart(DetectionCycleCoordinator cycle) =>
        cycle.OnPoll(false, true, false, false, stateWasPresent: true, stateIsAbsent: true,
            hardLinkLost: true, departureWarningStarted: true);

    /// <summary>完整链路：桌面离场 → 自动锁屏 → 检测到设备的那轮检测 → 确认可解锁 → 停留 → 提交解锁。</summary>
    [Fact]
    public void Departure_Reconnect_ConfirmUnlockable_SubmitUnlock_RecordsElapsedAndUnlockTime()
    {
        var (cycle, state, logs, clock) = Create();

        Depart(cycle);                                   // T0 离场
        clock.Advance(9);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(3);
        long roundStart = clock.Tick;                    // T12 本轮检测开始
        clock.Advance(1.5);
        cycle.OnPoll(true, true, true, false, false, false, false, false, roundStart); // 本轮检测到重新连接
        clock.Advance(0.5);
        var confirm = cycle.OnPoll(true, true, false, true, true, false, false, false); // 确认可解锁
        Assert.True(confirm.JustUnlockable);
        Assert.True(state.LockScreenUnlockable);
        Assert.Equal(2.0, state.DetectionLiveSeconds, 3);

        clock.Advance(4); // 可解锁界面停留不计入
        Assert.Equal(2.0, state.DetectionLiveSeconds, 3);
        long submitUnixMs = clock.UnixMs;
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(2.0, logs[0].Seconds, 3);
        Assert.Contains("本次检测 1.5 + 确认可解锁 0.5", logs[0].Format());
        Assert.Equal(2.0, state.DetectionDurations.Single(), 3);
        Assert.Equal(submitUnixMs, state.LastUnlockUnixMs);
        Assert.Equal(0, state.DetectionStartUnixMs);
        Assert.False(state.LockScreenUnlockable);
    }

    /// <summary>离场等待与之前无效的检测轮都不计入用时，只从成功检测到设备那一轮检测开始起算。</summary>
    [Fact]
    public void DepartureWaitAndFailedRounds_Excluded_OnlyDetectingRoundStartCounts()
    {
        var (cycle, state, logs, clock) = Create();
        Depart(cycle);
        clock.Advance(28);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        // 之前多轮检测均未发现设备，不得把等待时间计入
        for (int i = 0; i < 4; i++)
        {
            long failedStart = clock.Tick;
            clock.Advance(0.25);
            cycle.OnPoll(true, true, false, false, false, false, false, false, failedStart);
            clock.Advance(4);
        }
        long successfulStart = clock.Tick;
        clock.Advance(2.3);
        cycle.OnPoll(true, true, true, false, false, false, false, false, successfulStart);
        clock.Advance(0.4);
        cycle.OnPoll(true, true, false, true, true, false, false, false);
        clock.Advance(6);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(2.7, logs[0].Seconds, 3);
        Assert.Contains("本次检测 2.3 + 确认可解锁 0.4", logs[0].Format());
        Assert.Equal(2.7, state.DetectionDurations.Single(), 3);
        var client = state.Reload();
        Assert.Equal(2.7, client.DetectionDurations.Single(), 3);
        Assert.NotEmpty(DetectionCycleDisplay.FormatUnlockTime(client.LastUnlockUnixMs));
    }

    /// <summary>宽限期内仍可解锁时物理链路断开：绝不重启计时，已记录终点保持不变。</summary>
    [Fact]
    public void GraceLinkDrop_WhileStillUnlockable_KeepsRecordedEndpoint()
    {
        var (cycle, state, logs, clock) = Create(1.8, new[] { 1.8 });
        Depart(cycle);
        clock.Advance(4.5);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        cycle.OnPoll(true, true, true, false, false, false, false, false); // 检测到重新连接
        cycle.OnPoll(true, true, false, true, true, false, false, false); // 确认可解锁
        Assert.Equal(4.5, state.DetectionLiveSeconds, 3);

        clock.Advance(8);
        var grace = cycle.OnPoll(true, true, false, true, true, false, true, false);
        Assert.False(grace.Restarted);
        Assert.Equal(4.5, state.DetectionLiveSeconds, 3);

        clock.Advance(0.3);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(4.5, logs[0].Seconds, 3);
        Assert.Equal(new[] { 1.8, 4.5 }, state.DetectionDurations);
        Assert.Equal(0, cycle.Stats.RestartCount);
    }

    /// <summary>设备自锁屏起一直在场、未发生离场：不产生 0 秒样本，但仍记录本次解锁时间点。</summary>
    [Fact]
    public void AlreadyPresentAtLock_NoDeparture_DiscardsWithoutSampleButRecordsUnlockTime()
    {
        var (cycle, state, logs, clock) = Create(1.5, new[] { 1.5 });
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        cycle.OnPoll(true, true, true, true, true, false, false, false);
        long submitUnixMs = clock.UnixMs;
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.False(logs[0].Accepted);
        Assert.Contains("本次解锁周期未发生离场", logs[0].Format());
        Assert.Equal(new[] { 1.5 }, state.DetectionDurations);
        Assert.Equal(submitUnixMs, state.LastUnlockUnixMs);
    }

    /// <summary>同一锁屏周期内发生多次离场→重连：只统计提交解锁前最后一次完整原子段。</summary>
    [Fact]
    public void MultipleDepartures_OnlyLastAtomicSegmentBeforeSubmitCounts()
    {
        var (cycle, state, logs, clock) = Create();
        Depart(cycle);
        clock.Advance(20);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(2);
        cycle.OnPoll(true, true, true, false, false, false, false, false);
        clock.Advance(0.4);
        cycle.OnPoll(true, true, false, true, true, false, false, false); // 第一段完成（22.4 秒）

        clock.Advance(3);
        Depart(cycle); // 再次离场，废弃第一段，从新离场起算
        clock.Advance(5);
        cycle.OnPoll(true, true, true, false, false, false, false, false);
        clock.Advance(1.2);
        cycle.OnPoll(true, true, false, true, true, false, false, false); // 第二段完成（6.2 秒）
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(6.2, logs[0].Seconds, 3);
        Assert.Equal(6.2, state.DetectionDurations.Single(), 3);
        Assert.Equal(1, cycle.Stats.RestartCount);
    }

    /// <summary>连续三次解锁：时间点、平均值与界面签名每次都更新，且仅展示解锁时间与平均值。</summary>
    [Fact]
    public void EndToEnd_ThreeConsecutiveUnlocks_RefreshUnlockTimeAverageAndDisplay()
    {
        var (cycle, state, logs, clock) = Create();
        var signatures = new List<DetectionStatsView.Signature>();
        var durations = new[] { 2.4, 3.1, 1.9 };
        for (int i = 0; i < durations.Length; i++)
        {
            Depart(cycle);
            clock.Advance(durations[i] - 0.4);
            cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
            clock.Advance(0.3);
            cycle.OnPoll(true, true, true, false, false, false, false, false);
            clock.Advance(0.1);
            cycle.OnPoll(true, true, false, true, true, false, false, false);
            clock.Advance(4); // 停留不计
            Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

            var client = state.Reload();
            signatures.Add(DetectionStatsView.Of(client.LastDetectionSeconds, client.DetectionDurations,
                client.DetectionStartUnixMs, client.DetectionLiveSeconds, client.LastUnlockUnixMs));
            Assert.Equal(durations[i], client.DetectionDurations[^1], 3);
            Assert.Equal(durations.Take(i + 1).Average(), client.DetectionDurations.Average(), 3);
            Assert.Equal(DetectionNoteKind.Summary, DetectionCycleDisplay.ResolveNoteKind(false, false));
            Assert.Equal("detect_note", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.Summary));
            Assert.NotEmpty(DetectionCycleDisplay.FormatUnlockTime(client.LastUnlockUnixMs));
        }
        Assert.Equal(3, logs.Count);
        Assert.All(logs, l => Assert.True(l.Accepted));
        Assert.Equal(3, signatures.Distinct().Count());
        Assert.Equal(3, state.DetectionDurations.Count);
    }

    [Fact]
    public void Display_ResolveNoteKind_CoversEveryBranchAndKey()
    {
        Assert.Equal(DetectionNoteKind.RadioOff, DetectionCycleDisplay.ResolveNoteKind(true, true));
        Assert.Equal("detect_note_radio_off", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.RadioOff));
        Assert.Equal(DetectionNoteKind.Paused, DetectionCycleDisplay.ResolveNoteKind(false, true));
        Assert.Equal("detect_note_paused", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.Paused));
        Assert.Equal(DetectionNoteKind.Summary, DetectionCycleDisplay.ResolveNoteKind(false, false));
        Assert.Equal("detect_note", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.Summary));
        Assert.Equal("detect_note_none", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.None));
        Assert.Equal("", DetectionCycleDisplay.FormatUnlockTime(0));
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}$", DetectionCycleDisplay.FormatUnlockTime(1_700_000_000_000));
    }

    [Fact]
    public void Discard_SessionUnlockedWithoutConfirmingUnlockable()
    {
        var (cycle, state, logs, clock) = Create(1.2, new[] { 1.2 });
        Depart(cycle);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(3);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.False(logs[0].Accepted);
        Assert.Contains("未检测到重新连接", logs[0].Format());
        Assert.Equal(new[] { 1.2 }, state.DetectionDurations);
        Assert.Equal(0, state.DetectionStartUnixMs);
        Assert.False(state.LockScreenUnlockable);
        Assert.True(state.LastUnlockUnixMs > 0);
    }

    [Fact]
    public void Discard_PauseOrRadioOff_CancelsCycleWithoutSample()
    {
        var (cycle, state, logs, clock) = Create(1.2, new[] { 1.2 });
        Depart(cycle);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(1.5);
        Record(logs, cycle.Cancel("检测已暂停"));

        Assert.Single(logs);
        Assert.False(logs[0].Accepted);
        Assert.Contains("检测已暂停", logs[0].Format());
        Assert.Equal(new[] { 1.2 }, state.DetectionDurations);
        Assert.Equal(0, state.DetectionStartUnixMs);
    }

    [Fact]
    public void Discard_NoActiveCycle_ProducesNoCycleEndLog()
    {
        var (cycle, state, logs, _) = Create();
        Assert.Null(cycle.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.Null(cycle.Cancel("检测已暂停"));
        Assert.Null(cycle.Complete("会话已解锁"));
        Assert.Empty(logs);
        Assert.Equal(-1, state.LastDetectionSeconds);
        Assert.Equal(0, state.LastUnlockUnixMs);
    }

    [Fact]
    public void AnomalyBeforeConfirm_InvalidatesSegment_WaitsForNextDeparture()
    {
        var (cycle, state, logs, clock) = Create(1.5, new[] { 1.5 });
        Depart(cycle);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(2);
        var anomaly = cycle.OnPoll(true, true, false, false, false, false, true, false);
        Assert.True(anomaly.Restarted);
        Assert.Equal(0, state.DetectionStartUnixMs);
        // 未离场前直接确认可解锁：没有离场起点，不能写样本
        clock.Advance(1);
        cycle.OnPoll(true, true, true, true, true, false, false, false);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.False(logs[0].Accepted);
        Assert.Contains("本次解锁周期未发生离场", logs[0].Format());
        Assert.Equal(new[] { 1.5 }, state.DetectionDurations);
    }

    [Fact]
    public void Discard_OverlongAndClockRollback_Samples()
    {
        var (cycle1, state1, logs1, clock1) = Create(1.0, new[] { 1.0 });
        Depart(cycle1);
        clock1.Advance(601);
        cycle1.OnPoll(true, true, true, true, false, false, false, false);
        Record(logs1, cycle1.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.False(logs1[0].Accepted);
        Assert.Contains("耗时超过有效样本上限", logs1[0].Format());
        Assert.Equal(new[] { 1.0 }, state1.DetectionDurations);

        var (cycle2, state2, logs2, clock2) = Create(1.0, new[] { 1.0 });
        Depart(cycle2);
        clock2.Tick -= 500;
        cycle2.OnPoll(true, true, true, true, false, false, false, false);
        Record(logs2, cycle2.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.False(logs2[0].Accepted);
        Assert.Contains("未检测到重新连接", logs2[0].Format());
        Assert.Equal(new[] { 1.0 }, state2.DetectionDurations);
    }

    [Fact]
    public void Discard_ExceptionDuringCycle_InvalidatesAndRestarts()
    {
        var (cycle, state, logs, clock) = Create(1.0, new[] { 1.0 });
        Depart(cycle);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(2);
        cycle.OnPoll(true, true, true, false, false, false, false, false);

        cycle.LastSnapshotUnlockable = false;
        state.LockScreenUnlockable = false;
        state.DetectionLiveSeconds = 0;
        cycle.Restart(true, "检测过程出现异常");
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.False(logs[0].Accepted);
        Assert.Contains("未检测到重新连接", logs[0].Format());
        Assert.Equal(new[] { 1.0 }, state.DetectionDurations);
    }

    [Fact]
    public void Discard_StaleProgressOnAgentRestart_KeepsHistoryAndUnlockTime()
    {
        var (cycle, state, _, _) = Create(2.2, new[] { 2.2 });
        state.DetectionStartUnixMs = 1_700_000_000_000;
        state.DetectionLiveSeconds = 1.3;
        state.LockScreenUnlockable = true;
        state.LastUnlockUnixMs = 1_700_000_000_500;
        cycle.DiscardStaleProgress(workstationLocked: false);

        Assert.Equal(0, state.DetectionStartUnixMs);
        Assert.Equal(0, state.DetectionLiveSeconds);
        Assert.False(state.LockScreenUnlockable);
        Assert.Equal(1_700_000_000_500, state.LastUnlockUnixMs);
        Assert.Equal(new[] { 2.2 }, state.DetectionDurations);
    }

    [Fact]
    public void CycleEndLogs_AreInfoSafe_WithoutUsernameOrFullMac()
    {
        var (cycle, _, logs, clock) = Create();
        Depart(cycle);
        clock.Advance(2);
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        cycle.OnPoll(true, true, true, false, false, false, false, false);
        cycle.OnPoll(true, true, false, true, true, false, false, false);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        string text = string.Join("\n", logs.Select(l => l.Format()));
        Assert.Contains("锁屏周期结束", text);
        Assert.Contains("已记录", text);
        Assert.Contains("2.00", text);
        Assert.False(Regex.IsMatch(text, @"\b(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\b"), "日志不得包含完整 MAC");
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", text);

        var redacted = DetectionCycleLog.Discarded("设备 AA:BB:CC:DD:EE:FF 下线", 0).Format();
        Assert.Contains("[MAC]", redacted);
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", redacted);
    }
}
