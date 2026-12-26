using System.Text.Json;
using System.Text.RegularExpressions;
using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

/// <summary>模拟 state.json 中识别耗时相关字段，字段名与 AgentState 一致。</summary>
public sealed class DetectionCycleStateSnapshot : IDetectionCycleState
{
    public double LastDetectionSeconds { get; set; } = -1;
    public List<double> DetectionDurations { get; set; } = new();
    public long DetectionStartUnixMs { get; set; }
    public double DetectionLiveSeconds { get; set; }
    public bool LockScreenUnlockable { get; set; }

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

    /// <summary>
    /// 复现：锁屏 → 可解锁 → 链路断开但仍在宽限期内（unlockable 仍为 true）→ 提交解锁。
    /// 修复前 DetectionAnomaly 因 hardLinkLost 重启计时，终点被重置为 0 毫秒样本而丢弃，
    /// 导致「本次检测耗时」停留在上一轮数值。
    /// </summary>
    [Fact]
    public void GraceLinkDrop_WhileStillUnlockable_KeepsRecordedEndpoint()
    {
        var (cycle, state, logs, clock) = Create(1.8, new[] { 1.8 });

        // 1) 进入锁屏，2.5 秒后置为可解锁
        Record(logs, cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面"));
        clock.Advance(2.5);
        // 链路宽限期内 result.Confirmed 仍为 true，CP 放行条件仍满足
        Assert.True(UnlockablePresence.IsReady(true, "Present", "AA:BB:CC:DD:EE:FF",
            true, true, true, clock.UnixMs / 1000 - 2, clock.UnixMs / 1000, requireConnectedLink: true));
        var first = cycle.OnPoll(true, true,
            unlockable: true, stateWasPresent: true, stateIsAbsent: false,
            hardLinkLost: false, departureWarningStarted: false, "设备不在场/链路丢失");
        Assert.True(first.JustUnlockable);
        Assert.Equal(2.5, state.DetectionLiveSeconds, 3);
        Assert.True(state.LockScreenUnlockable);

        // 2) 在可解锁界面停留 8 秒：终点冻结，不累加
        clock.Advance(8);
        Assert.Equal(2.5, DetectionCycleDisplay.CurrentSeconds(state, clock.UnixMs), 3);

        // 3) 物理链路断开，但 5 秒宽限期内 snapshot.Connected 仍为 true、unlockable 仍为 true
        var grace = cycle.OnPoll(true, true,
            unlockable: true, stateWasPresent: true, stateIsAbsent: false,
            hardLinkLost: true, departureWarningStarted: false, "设备不在场/链路丢失");
        Assert.False(grace.Restarted);
        Assert.Equal(2.5, state.DetectionLiveSeconds, 3);

        // 4) 提交解锁进入桌面：落盘刷新「本次检测耗时」
        clock.Advance(0.3);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(2.5, logs[0].Seconds, 3);
        Assert.Equal(2.5, state.LastDetectionSeconds, 3);
        Assert.Equal(new[] { 1.8, 2.5 }, state.DetectionDurations);
        Assert.Equal(0, cycle.Stats.RestartCount);
        Assert.Equal(DetectionNoteKind.Last, DetectionCycleDisplay.ResolveNoteKind(
            false, false, false, 0, state.LastDetectionSeconds));
    }

    /// <summary>不检查中间重启标记，直接验证最终落盘结果，明确记录修复前的样本丢弃后果。</summary>
    [Fact]
    public void GraceLinkDrop_SubmitUnlock_RefreshesLastAndAverage()
    {
        var (cycle, state, logs, clock) = Create(1.8, new[] { 1.8 });
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(2.5);
        cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        clock.Advance(8);
        cycle.OnPoll(true, true, true, true, false, true, false, "设备不在场/链路丢失");
        clock.Advance(0.3);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(2.5, state.LastDetectionSeconds, 3);
        Assert.Equal(2.15, state.DetectionDurations.Average(), 3);
        Assert.Contains("已记录", logs[0].Format());
    }

    [Theory]
    [InlineData(false, true, false, false, false)]
    [InlineData(true, false, true, true, true)]
    [InlineData(true, false, false, true, false)]
    [InlineData(true, false, false, false, true)]
    public void ShouldRestart_WhileUnlockable_IsAlwaysFalse(
        bool wasUnlockable, bool stateWasPresent, bool stateIsAbsent,
        bool hardLinkLost, bool departureWarningStarted)
    {
        Assert.False(DetectionAnomaly.ShouldRestart(
            true, wasUnlockable, unlockable: true,
            stateWasPresent, stateIsAbsent, hardLinkLost, departureWarningStarted));
    }

    /// <summary>端到端：连续三次解锁，含宽限期链路断开，客户端从 state.json 只读刷新且签名每次变化。</summary>
    [Fact]
    public void EndToEnd_ThreeConsecutiveUnlocks_RefreshLastAverageAndDisplay()
    {
        var (cycle, state, logs, clock) = Create();
        var signatures = new List<DetectionStatsView.Signature>();
        var durations = new[] { 2.4, 3.1, 1.9 };
        for (int i = 0; i < durations.Length; i++)
        {
            Record(logs, cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面"));
            clock.Advance(durations[i]);
            cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
            clock.Advance(4); // 停留时间不计
            if (i == 1)
                cycle.OnPoll(true, true, true, true, false, true, true, "设备不在场/链路丢失");
            Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

            // 客户端只读 state.json 并解析签名，与 MainWindow.RefreshStatus 的刷新条件一致
            var client = state.Reload();
            signatures.Add(DetectionStatsView.Of(client.LastDetectionSeconds, client.DetectionDurations,
                client.DetectionStartUnixMs, DetectionCycleDisplay.CurrentSeconds(client, clock.UnixMs)));
            Assert.Equal(durations[i], client.LastDetectionSeconds, 3);
            Assert.Equal(durations.Take(i + 1).Average(), client.DetectionDurations.Average(), 3);
            Assert.Equal(DetectionNoteKind.Last, DetectionCycleDisplay.ResolveNoteKind(
                false, false, false, DetectionCycleDisplay.CurrentSeconds(client, clock.UnixMs), client.LastDetectionSeconds));
        }
        Assert.Equal(3, logs.Count);
        Assert.All(logs, l => Assert.True(l.Accepted));
        Assert.Equal(3, signatures.Distinct().Count());
        Assert.Equal(3, state.DetectionDurations.Count);
    }

    [Fact]
    public void Display_ResolveNoteKind_CoversEveryBranchAndKey()
    {
        Assert.Equal(DetectionNoteKind.RadioOff,
            DetectionCycleDisplay.ResolveNoteKind(true, true, true, 1.2, 2.0));
        Assert.Equal("detect_note_radio_off", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.RadioOff));

        Assert.Equal(DetectionNoteKind.Paused,
            DetectionCycleDisplay.ResolveNoteKind(false, true, true, 1.2, 2.0));
        Assert.Equal("detect_note_paused", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.Paused));

        Assert.Equal(DetectionNoteKind.Live,
            DetectionCycleDisplay.ResolveNoteKind(false, false, true, 1.2, 2.0));
        Assert.Equal("detect_note_live", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.Live));

        Assert.Equal(DetectionNoteKind.Last,
            DetectionCycleDisplay.ResolveNoteKind(false, false, false, 0, 2.0));
        Assert.Equal("detect_note", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.Last));

        Assert.Equal(DetectionNoteKind.None,
            DetectionCycleDisplay.ResolveNoteKind(false, false, false, 0, -1));
        Assert.Equal("detect_note_none", DetectionCycleDisplay.NoteKeyFor(DetectionNoteKind.None));
    }

    [Fact]
    public void Discard_SessionUnlockedWithoutUnlockableSnapshot()
    {
        var (cycle, state, logs, clock) = Create(1.2, new[] { 1.2 });
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(3);
        // 锁屏期间未置为可解锁（用户输入 PIN 或未靠近）即离开锁屏
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.False(logs[0].Accepted);
        Assert.Contains("未置为可解锁", logs[0].Format());
        Assert.Equal(1.2, state.LastDetectionSeconds, 3);
        Assert.Single(state.DetectionDurations);
        Assert.Equal(0, state.DetectionStartUnixMs);
        Assert.False(state.LockScreenUnlockable);
    }

    [Fact]
    public void Discard_PauseOrRadioOff_CancelsCycleWithoutSample()
    {
        var (cycle, state, logs, clock) = Create(1.2, new[] { 1.2 });
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(1.5);
        Record(logs, cycle.Cancel("检测已暂停"));

        Assert.Single(logs);
        Assert.False(logs[0].Accepted);
        Assert.Contains("检测已暂停", logs[0].Format());
        Assert.Contains("1.50", logs[0].Format());
        Assert.Equal(1.2, state.LastDetectionSeconds, 3);
        Assert.Equal(0, state.DetectionStartUnixMs);
        Assert.Null(cycle.OnSessionTransition(true, false, true, "会话已解锁")); // 无重复日志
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
    }

    [Fact]
    public void UnlockableTrulyLost_RestartsThenQuickReacquire_RecordsShortSample()
    {
        var (cycle, state, logs, clock) = Create(1.5, new[] { 1.5 });
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(2.0);
        cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        clock.Advance(5);
        // 放行真正失效：wasUnlockable=true, unlockable=false → 必须重起
        var failed = cycle.OnPoll(true, true, false, true, true, true, true, "设备下线/放行条件失效");
        Assert.True(failed.Restarted);
        Assert.Equal(1, cycle.Stats.RestartCount);
        // 20ms 后重新满足放行：重起后的新原子过程合法完成
        clock.Advance(0.02);
        cycle.OnPoll(true, true, true, false, false, false, false, "设备不在场/链路丢失");
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(0.02, state.LastDetectionSeconds, 3);
        Assert.Equal(new[] { 1.5, 0.02 }, state.DetectionDurations);
    }

    [Fact]
    public void Discard_OverlongAndClockRollback_Samples()
    {
        // 超过 600 秒上限
        var (cycle1, state1, logs1, clock1) = Create(1.0, new[] { 1.0 });
        cycle1.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock1.Advance(601);
        cycle1.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        Record(logs1, cycle1.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.False(logs1[0].Accepted);
        Assert.Contains("耗时超过有效样本上限", logs1[0].Format());
        Assert.Equal(1.0, state1.LastDetectionSeconds, 3);

        // 单调时钟回退：MarkUnlockableSnapshot 拒绝早于起点的终点，等价「未置为可解锁」
        var (cycle2, state2, logs2, clock2) = Create(1.0, new[] { 1.0 });
        cycle2.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock2.Tick -= 500;
        cycle2.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        Record(logs2, cycle2.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.False(logs2[0].Accepted);
        Assert.Contains("未置为可解锁", logs2[0].Format());
        Assert.Equal(1.0, state2.LastDetectionSeconds, 3);

        // 所有丢弃原因文案均有明确映射（含 Complete 的时钟回退防御分支）
        Assert.Equal("未启动计时", DetectionStats.ReasonText(DetectionSampleDiscardReason.NotRunning));
        Assert.Equal("未置为可解锁", DetectionStats.ReasonText(DetectionSampleDiscardReason.NoUnlockableSnapshot));
        Assert.Equal("时钟回退", DetectionStats.ReasonText(DetectionSampleDiscardReason.ClockRollback));
        Assert.Equal("耗时超过有效样本上限", DetectionStats.ReasonText(DetectionSampleDiscardReason.TooLong));
        Assert.Equal("周期已作废", DetectionStats.ReasonText(DetectionSampleDiscardReason.Cancelled));
    }

    [Fact]
    public void Discard_AnomalyBeforeUnlockable_RestartsAndSamplesOnlyFinalProcess()
    {
        var (cycle, state, logs, clock) = Create();
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(1.5);
        // 尚未置为可解锁时物理链路断开：原子过程作废重起
        var anomaly = cycle.OnPoll(true, true, false, true, false, true, false, "设备不在场/链路丢失");
        Assert.True(anomaly.Restarted);
        Assert.Equal(0, state.DetectionLiveSeconds);
        clock.Advance(2.8);
        cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs); // 重启不写日志，仅周期结束记一条
        Assert.True(logs[0].Accepted);
        Assert.Equal(2.8, state.LastDetectionSeconds, 3);
    }

    [Fact]
    public void Discard_ExceptionDuringCycle_InvalidatesAndRestarts()
    {
        var (cycle, state, logs, clock) = Create(1.0, new[] { 1.0 });
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(2.0);
        cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");

        // 对应 LoopAsync catch：InvalidatePresence 清证据后再 RestartDetectionCycle
        cycle.LastSnapshotUnlockable = false;
        state.LockScreenUnlockable = false;
        state.DetectionLiveSeconds = 0;
        cycle.Restart(true, "检测过程出现异常");
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.False(logs[0].Accepted);
        Assert.Contains("未置为可解锁", logs[0].Format());
        Assert.Equal(1.0, state.LastDetectionSeconds, 3);
    }

    [Fact]
    public void Discard_StaleProgressOnAgentRestart_KeepsHistoryOnly()
    {
        var (cycle, state, _, _) = Create(2.2, new[] { 2.2 });
        state.DetectionStartUnixMs = 1_700_000_000_000;
        state.DetectionLiveSeconds = 1.3;
        state.LockScreenUnlockable = true;
        cycle.DiscardStaleProgress(workstationLocked: false);

        Assert.Equal(0, state.DetectionStartUnixMs);
        Assert.Equal(0, state.DetectionLiveSeconds);
        Assert.False(state.LockScreenUnlockable);
        Assert.Equal(2.2, state.LastDetectionSeconds, 3);
        Assert.Single(state.DetectionDurations);
    }

    /// <summary>
    /// 实机日志暴露的第二个根因：设备自锁屏起就在场时，CheckSessionTransition 的 Start
    /// 与同一轮 PollOnceAsync 的 MarkUnlockableSnapshot 落在同一帧，真实耗时 0~20ms，
    /// 旧 0.05s 下限门槛把正常样本丢弃，导致界面不刷新。
    /// </summary>
    [Fact]
    public void AlreadyPresentAtLock_SamePollStartAndUnlockable_RecordsSample()
    {
        var (cycle, state, logs, _) = Create(1.5, new[] { 1.5 });
        Record(logs, cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面"));
        cycle.Stats.MarkDeviceDetected(cycle.Stats.StartTickMs);
        var poll = cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        Assert.True(poll.JustUnlockable);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(0, state.LastDetectionSeconds, 3);
        Assert.Equal(new[] { 1.5, 0.0 }, state.DetectionDurations);
    }

    [Fact]
    public void CycleEndLogs_AreInfoSafe_WithoutUsernameOrFullMac()
    {
        var (cycle, state, logs, clock) = Create();
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面");
        clock.Advance(2.0);
        cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));

        string text = string.Join("\n", logs.Select(l => l.Format()));
        Assert.Contains("锁屏周期结束", text);
        Assert.Contains("已记录", text);
        Assert.Contains("2.00", text);
        Assert.False(Regex.IsMatch(text, @"\b(?:[0-9A-Fa-f]{2}:){5}[0-9A-Fa-f]{2}\b"), "日志不得包含完整 MAC");
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", text);

        // 防御性脱敏：即便原因文本误带 MAC 也要替换
        var redacted = DetectionCycleLog.Discarded("设备 AA:BB:CC:DD:EE:FF 下线", 0).Format();
        Assert.Contains("[MAC]", redacted);
        Assert.DoesNotContain("AA:BB:CC:DD:EE:FF", redacted);
    }

    /// <summary>锁屏强制断连后停留 1 秒才开始检测：保持期内不放行、不计时，结束后才起算并采样。</summary>
    [Fact]
    public void LockHold_ForcedOfflineOneSecond_DelaysDetectionAndRecordsSample()
    {
        var (cycle, state, logs, clock) = Create(1.5, new[] { 1.5 });
        var lockAt = clock.Now;
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面", lockAt, 1.0);
        Assert.True(cycle.HoldActive);
        Assert.False(cycle.CycleActive);
        Assert.Equal(0, state.DetectionStartUnixMs);

        // 保持期内即使链路恢复、设备已可解锁，也绝不置放行或冻结终点
        clock.Advance(0.4);
        var held = cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        Assert.False(held.Restarted);
        Assert.False(held.JustUnlockable);
        Assert.False(cycle.CycleActive);
        Assert.False(state.LockScreenUnlockable);
        Assert.False(cycle.TryEndHold(clock.Now));

        // 满 1 秒后恢复链路并起算检测周期，2 秒后置为可解锁，再提交解锁
        clock.Advance(0.6);
        Assert.True(cycle.TryEndHold(clock.Now));
        Assert.False(cycle.HoldActive);
        cycle.Start(true, "锁屏停留 1 秒后开始检测");
        Assert.True(cycle.CycleActive);
        clock.Advance(2.0);
        cycle.OnPoll(true, true, true, true, false, false, false, "设备不在场/链路丢失");
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.Single(logs);
        Assert.True(logs[0].Accepted);
        Assert.Equal(2.0, state.LastDetectionSeconds, 3);
        Assert.Equal(new[] { 1.5, 2.0 }, state.DetectionDurations);
    }

    /// <summary>保持期内手动提交解锁：立即结束保持期，不写样本，不污染历史平均值。</summary>
    [Fact]
    public void LockHold_UnlockedBeforeDelayEnd_DiscardsWithoutSample()
    {
        var (cycle, state, logs, clock) = Create(1.5, new[] { 1.5 });
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面", clock.Now, 1.0);
        clock.Advance(0.3);
        Record(logs, cycle.OnSessionTransition(true, false, true, "会话已解锁"));
        Assert.False(cycle.HoldActive);
        Assert.Empty(logs);
        Assert.Equal(1.5, state.LastDetectionSeconds, 3);
        Assert.Single(state.DetectionDurations);
    }

    /// <summary>延迟为 0 时与旧行为一致：锁屏边沿立即启动检测周期。</summary>
    [Fact]
    public void LockHold_ZeroDelay_StartsImmediately()
    {
        var (cycle, _, _, clock) = Create();
        cycle.OnSessionTransition(false, true, true, "进入锁屏 / 登录界面", clock.Now, 0);
        Assert.False(cycle.HoldActive);
        Assert.True(cycle.CycleActive);
    }
}
