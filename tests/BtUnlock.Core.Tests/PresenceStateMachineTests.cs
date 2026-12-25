using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

public sealed class PresenceStateMachineTests
{
    private static readonly DateTime T0 = new(2026, 12, 25, 4, 0, 0, DateTimeKind.Local);

    private static PresencePolicy Policy(bool requireConnected = true, bool enabled = true,
        bool paused = false, bool radio = true, bool autoLock = true, int absentConfirm = 2,
        int lockGrace = 5, int cooldown = 10, int linkGrace = 5,
        int warnSec = 5, int countdownSec = 4) => new(
        Enabled: enabled, Paused: paused, AutoUnlock: true, AutoLock: autoLock,
        RadioAvailable: radio, RequireConnectedLink: requireConnected,
        StrictPairedOnly: true, UnlockRssiThreshold: -70, LockRssiThreshold: -85,
        FreshEvidenceWindowSec: 10, LinkGraceSec: linkGrace, PokeFreshSec: 12,
        PresentConfirmCount: 1, AbsentConfirmCount: absentConfirm,
        LockGraceSec: lockGrace, SignalLossTimeoutSec: 15, AutoLockCooldownSec: cooldown,
        ReconnectRetryCount: 1, ReconnectRetryIntervalSec: 1, ProbeTimeoutMs: 1500,
        DepartureWarningSec: warnSec, LockCountdownSec: countdownSec);

    private static DeviceObservation Obs(bool paired = true, bool connected = true, int rssi = -55,
        bool ble = false, DateTime? bleSeen = null, DateTime? poke = null, DateTime? lastConnected = null) => new(
        Key: "E0806BB88895", Authorized: true, Paired: paired, ConfigPaired: paired,
        Connected: connected, Rssi: rssi,
        LastSeen: connected && paired ? T0 : T0.AddSeconds(-60),
        BleSeen: ble ? (bleSeen ?? T0) : null,
        BleRssi: ble ? -45 : -127,
        PokeOkAt: poke, LastConnectedAt: lastConnected);

    private static PresenceTick Tick(PresencePolicy p, IReadOnlyList<DeviceObservation> devices,
        DateTime now, bool stillPresent = false, bool locked = false) =>
        new(p, devices, locked, stillPresent, now);

    [Fact]
    public void RequireConnectedLink_BleBroadcastAlone_NeverConfirmPresent()
    {
        var p = Policy(requireConnected: true);
        var obs = Obs(paired: true, connected: false, rssi: -127, ble: true, bleSeen: T0);
        var state = new PresenceMachineState();
        for (int i = 0; i < 20; i++)
        {
            var r = PresenceStateMachine.Step(Tick(p, new[] { obs }, T0.AddSeconds(i)), state);
            state = r.Next;
            Assert.False(r.Confirmed);
            Assert.NotEqual(PresenceState.Present, r.Next.State);
            Assert.False(r.ShouldLock);
        }
    }

    [Fact]
    public void RequireConnectedLink_PairedAndMeasuredConnected_BecomesPresent()
    {
        var p = Policy(requireConnected: true);
        var obs = Obs(paired: true, connected: true, rssi: -50);
        var r = PresenceStateMachine.Step(Tick(p, new[] { obs }, T0), new PresenceMachineState());
        Assert.True(r.Confirmed);
        Assert.Equal(PresenceState.Present, r.Next.State);
        Assert.Equal("E0806BB88895", r.ActiveKey);
        Assert.Equal(T0, r.Next.LastAnySignalAt);
    }

    [Fact]
    public void RequireConnectedLink_ConnectedButUnpaired_NeverConfirmPresent()
    {
        var p = Policy(requireConnected: true);
        var obs = Obs(paired: false, connected: true, rssi: -40);
        var r = PresenceStateMachine.Step(Tick(p, new[] { obs }, T0), new PresenceMachineState());
        Assert.False(r.Confirmed);
        Assert.NotEqual(PresenceState.Present, r.Next.State);
    }

    [Fact]
    public void RequireConnectedLink_PokeCacheAlone_NeverConfirmPresent()
    {
        var p = Policy(requireConnected: true);
        var obs = Obs(paired: true, connected: false, rssi: -127, poke: T0);
        var r = PresenceStateMachine.Step(Tick(p, new[] { obs }, T0), new PresenceMachineState());
        Assert.False(r.Confirmed);
        Assert.NotEqual(PresenceState.Present, r.Next.State);
    }

    [Fact]
    public void LinkGrace_FrequentBriefDisconnects_KeepsPresent()
    {
        var p = Policy(requireConnected: true);
        var state = new PresenceMachineState();
        DateTime? lastConnected = null;
        for (int sec = 0; sec <= 24; sec++)
        {
            var now = T0.AddSeconds(sec);
            // 每 3 秒实测连通 1 秒，其余 2 秒链路瞬断，全部落在 5 秒宽限内
            bool connected = sec % 3 == 0;
            if (connected) lastConnected = now;
            var obs = Obs(paired: true, connected: connected,
                rssi: connected ? -55 : -127, lastConnected: lastConnected);
            var r = PresenceStateMachine.Step(Tick(p, new[] { obs }, now), state);
            state = r.Next;
            Assert.True(r.Confirmed, $"disconnect gap at t={sec}s should stay within link grace");
            Assert.Equal(PresenceState.Present, state.State);
            Assert.False(r.ShouldLock);
            // 宽限期内绝不能刷新 LastAnySignalAt
            Assert.Equal(lastConnected!.Value, state.LastAnySignalAt);
        }
    }

    [Fact]
    public void LinkGrace_AfterGraceExpires_TransitionsToAbsent()
    {
        var p = Policy(requireConnected: true, absentConfirm: 1, lockGrace: 0, cooldown: 0);
        var connected = Obs(paired: true, connected: true, lastConnected: T0);
        var state = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0),
            new PresenceMachineState()).Next;
        Assert.Equal(PresenceState.Present, state.State);
        Assert.Equal(T0, state.LastAnySignalAt);

        var gone = Obs(paired: true, connected: false, rssi: -127, lastConnected: T0);
        bool locked = false;
        for (int sec = 1; sec <= 30; sec++)
        {
            var now = T0.AddSeconds(sec);
            var r = PresenceStateMachine.Step(Tick(p, new[] { gone }, now), state);
            state = r.Next;
            if (sec <= 4)
            {
                Assert.True(r.Confirmed, $"t={sec}s should be inside 5s link grace");
                Assert.Equal(PresenceState.Present, state.State);
                Assert.Equal(T0, state.LastAnySignalAt);
            }
            else
            {
                Assert.False(r.Confirmed);
                Assert.Equal(T0, state.LastAnySignalAt);
            }
            if (r.ShouldLock) { locked = true; break; }
        }
        Assert.True(locked);
        Assert.Equal(PresenceState.Absent, state.State);
    }

    [Fact]
    public void LinkGrace_UnauthorizedOrPausedOrRadioOff_ImmediatelyInvalid()
    {
        var p = Policy(requireConnected: true);
        var connected = Obs(paired: true, connected: true, lastConnected: T0);
        var present = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0),
            new PresenceMachineState()).Next;
        var withinGrace = Obs(paired: true, connected: false, rssi: -127, lastConnected: T0);

        var unauthorized = withinGrace with { Authorized = false };
        var r1 = PresenceStateMachine.Step(Tick(p, new[] { unauthorized }, T0.AddSeconds(2)), present);
        Assert.False(r1.Confirmed);

        var paused = p with { Paused = true };
        var r2 = PresenceStateMachine.Step(Tick(paused, new[] { withinGrace }, T0.AddSeconds(2)), present);
        Assert.Equal(PresenceState.Unknown, r2.Next.State);

        var radioOff = p with { RadioAvailable = false };
        var r3 = PresenceStateMachine.Step(Tick(radioOff, new[] { withinGrace }, T0.AddSeconds(2)), present);
        Assert.Equal(PresenceState.Unknown, r3.Next.State);
    }

    [Fact]
    public void ReconnectAttempts_SingleSourceAccumulatesAndResets()
    {
        var p = Policy(requireConnected: true);
        var connected = Obs(paired: true, connected: true);
        var state = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0),
            new PresenceMachineState()).Next;
        var gone = Obs(paired: true, connected: false, rssi: -127);

        var r1 = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(1)), state);
        Assert.True(r1.Next.Reconnecting);
        Assert.Equal(0, r1.Next.ReconnectAttempts);

        state = PresenceStateMachine.RecordReconnectAttempt(r1.Next, T0.AddSeconds(2));
        state = PresenceStateMachine.RecordReconnectAttempt(state, T0.AddSeconds(3));
        Assert.Equal(2, state.ReconnectAttempts);

        // 下一轮 Step 不得覆盖异步探测累计的计数
        var r2 = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(4)), state);
        Assert.True(r2.Next.Reconnecting);
        Assert.Equal(2, r2.Next.ReconnectAttempts);

        // 连接恢复后归零；非重连阶段的迟到探测回调不应污染计数
        var r3 = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0.AddSeconds(5)), r2.Next);
        Assert.False(r3.Next.Reconnecting);
        Assert.Equal(0, r3.Next.ReconnectAttempts);
        Assert.Same(r3.Next, PresenceStateMachine.RecordReconnectAttempt(r3.Next, T0.AddSeconds(6)));
    }

    [Fact]
    public void LegacyMode_BleOnly_StillConfirmsWhenRequireConnectedLinkFalse()
    {
        var p = Policy(requireConnected: false);
        var obs = Obs(paired: true, connected: false, rssi: -127, ble: true, bleSeen: T0);
        var r = PresenceStateMachine.Step(Tick(p, new[] { obs }, T0), new PresenceMachineState());
        Assert.True(r.Confirmed);
        Assert.Equal(PresenceState.Present, r.Next.State);
    }

    [Fact]
    public void ConnectedThenBleOnly_DisconnectsAndEventuallyLocks()
    {
        var p = Policy(requireConnected: true, absentConfirm: 1, lockGrace: 0, cooldown: 0);
        var connected = Obs(paired: true, connected: true);
        var r = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0), new PresenceMachineState());
        Assert.Equal(PresenceState.Present, r.Next.State);

        //  Subsequent polls: radio still on, BLE broadcast seen, but ACL link is gone
        var bleOnly = Obs(paired: true, connected: false, rssi: -127, ble: true, bleSeen: T0.AddSeconds(1));
        var state = r.Next;
        bool locked = false;
        for (int i = 1; i <= 20; i++)
        {
            var res = PresenceStateMachine.Step(
                Tick(p, new[] { bleOnly with { BleSeen = T0.AddSeconds(i) } },
                    T0.AddSeconds(i), stillPresent: false), state);
            state = res.Next;
            Assert.False(res.Confirmed);
            if (res.ShouldLock) { locked = true; break; }
        }
        Assert.True(locked);
        Assert.Equal(PresenceState.Absent, state.State);
    }

    [Fact]
    public void PendingLock_CancelledWhenStillPresentRecheckSucceeds()
    {
        var p = Policy(requireConnected: true, absentConfirm: 1, lockGrace: 0, cooldown: 0);
        var connected = Obs(paired: true, connected: true);
        var present = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0), new PresenceMachineState()).Next;
        var gone = Obs(paired: true, connected: false, rssi: -127);
        // 超过重连确认总预算（6 秒）后才进入离开判定
        var state = present;
        PresenceMachineResult absent = default!;
        for (int i = 1; i <= 25; i++)
        {
            absent = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(i)), state);
            state = absent.Next;
            if (state.State == PresenceState.Absent) break;
        }
        Assert.Equal(PresenceState.Absent, state.State);
        var check = PresenceStateMachine.Step(
            Tick(p, new[] { gone }, T0.AddSeconds(26), stillPresent: true), state);
        Assert.False(check.ShouldLock);
        Assert.Equal(PresenceState.Present, check.Next.State);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public void HardGate_OffOrDisabledOrRadioOff_ResetsToUnknown(bool paused, bool enabled, bool radio)
    {
        var p = Policy(enabled: enabled, paused: paused, radio: radio);
        var connected = Obs(paired: true, connected: true);
        var r = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0), new PresenceMachineState());
        Assert.Equal(PresenceState.Unknown, r.Next.State);
        Assert.False(r.Confirmed);
        Assert.False(r.ShouldPresent);
        Assert.False(r.ShouldLock);
    }

    [Fact]
    public void DepartureWarning_At5Seconds_ThenLocks4SecondsLater()
    {
        var p = Policy(requireConnected: true, absentConfirm: 1, lockGrace: 0, cooldown: 0);
        var connected = Obs(paired: true, connected: true, lastConnected: T0);
        var state = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0),
            new PresenceMachineState()).Next;
        Assert.Equal(PresenceState.Present, state.State);

        var gone = Obs(paired: true, connected: false, rssi: -127, lastConnected: T0);
        foreach (int sec in new[] { 1, 2, 3, 4 })
        {
            var r = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(sec)), state);
            state = r.Next;
            Assert.False(r.DepartureWarning, $"t={sec}s should still wait");
            Assert.False(r.ShouldLock);
            Assert.Equal(PresenceState.Present, state.State);
        }

        foreach (int sec in new[] { 5, 6, 7, 8 })
        {
            var r = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(sec)), state);
            state = r.Next;
            Assert.True(r.DepartureWarning, $"t={sec}s should show departure warning");
            Assert.False(r.ShouldLock, $"t={sec}s must wait full 4-second countdown");
            Assert.Equal(PresenceState.Absent, state.State);
        }

        var at9 = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(9)), state);
        Assert.True(at9.ShouldLock, "t=9s should lock after 5s + 4s");
        Assert.False(at9.DepartureWarning);
    }

    [Fact]
    public void DepartureWarning_CancelledWhenDeviceReturnsDuringCountdown()
    {
        var p = Policy(requireConnected: true, absentConfirm: 1, lockGrace: 0, cooldown: 0);
        var connected = Obs(paired: true, connected: true);
        var state = PresenceStateMachine.Step(Tick(p, new[] { connected }, T0),
            new PresenceMachineState()).Next;
        var gone = Obs(paired: true, connected: false, rssi: -127);

        var at5 = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(5)), state);
        Assert.True(at5.DepartureWarning);
        var back = Obs(paired: true, connected: true, lastConnected: T0.AddSeconds(8));
        var at8 = PresenceStateMachine.Step(Tick(p, new[] { back }, T0.AddSeconds(8)), at5.Next);
        Assert.Equal(PresenceState.Present, at8.Next.State);
        Assert.False(at8.DepartureWarning);
        Assert.Equal(default, at8.Next.PendingLockAt);

        // 设备持续在场，原 4 秒锁定倒计时彻底作废
        var check = PresenceStateMachine.Step(Tick(p, new[] { back }, T0.AddSeconds(12)), at8.Next);
        Assert.False(check.ShouldLock);
        Assert.False(check.DepartureWarning);
    }

    [Fact]
    public void DepartureWindow_DeviceReturnsWithinFirst5Seconds_ResetsFullWindow()
    {
        var p = Policy(requireConnected: true, absentConfirm: 1, lockGrace: 0, cooldown: 0);
        var state = PresenceStateMachine.Step(Tick(p, new[] { Obs(paired: true, connected: true) }, T0),
            new PresenceMachineState()).Next;
        var gone = Obs(paired: true, connected: false, rssi: -127);
        for (int sec = 1; sec <= 3; sec++)
            state = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(sec)), state).Next;

        // 第 4 秒（尚未进入预警）设备重新连上：重算完整 5 秒确认窗口
        var back = Obs(paired: true, connected: true, lastConnected: T0.AddSeconds(4));
        var r4 = PresenceStateMachine.Step(Tick(p, new[] { back }, T0.AddSeconds(4)), state);
        Assert.Equal(PresenceState.Present, r4.Next.State);
        Assert.Equal(T0.AddSeconds(4), r4.Next.LastAnySignalAt);

        for (int sec = 5; sec <= 8; sec++)
        {
            var r = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(sec)), r4.Next);
            Assert.False(r.DepartureWarning);
            Assert.False(r.ShouldLock);
            Assert.Equal(PresenceState.Present, r.Next.State);
        }
        var at9 = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(9)), r4.Next);
        Assert.True(at9.DepartureWarning, "t=9s is 5s after re-detection at t=4s");
        Assert.False(at9.ShouldLock);
    }

    [Fact]
    public void DepartureWarning_NotShownWhenAutoLockDisabled()
    {
        var p = Policy(requireConnected: true, autoLock: false, absentConfirm: 1, lockGrace: 0, cooldown: 0);
        var state = PresenceStateMachine.Step(Tick(p, new[] { Obs(paired: true, connected: true) }, T0),
            new PresenceMachineState()).Next;
        var gone = Obs(paired: true, connected: false, rssi: -127);
        for (int sec = 1; sec <= 12; sec++)
        {
            var r = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(sec)), state);
            state = r.Next;
            Assert.False(r.DepartureWarning);
            Assert.False(r.ShouldLock);
        }
        Assert.Equal(PresenceState.Absent, state.State);
    }

    [Fact]
    public void DepartureWarning_CancelledByStillPresentRecheck()
    {
        var p = Policy(requireConnected: true, absentConfirm: 1, lockGrace: 0, cooldown: 0);
        var state = PresenceStateMachine.Step(Tick(p, new[] { Obs(paired: true, connected: true) }, T0),
            new PresenceMachineState()).Next;
        var gone = Obs(paired: true, connected: false, rssi: -127);
        for (int sec = 1; sec <= 6; sec++)
            state = PresenceStateMachine.Step(Tick(p, new[] { gone }, T0.AddSeconds(sec)), state).Next;

        var recheck = PresenceStateMachine.Step(
            Tick(p, new[] { gone }, T0.AddSeconds(7), stillPresent: true), state);
        Assert.False(recheck.ShouldLock);
        Assert.False(recheck.DepartureWarning);
        Assert.Equal(PresenceState.Present, recheck.Next.State);
    }
}
