using System;
using System.Collections.Generic;
using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

/// <summary>离场锁屏守卫（用户空闲 30 秒 + Uncached 仅作不锁屏证据）纯逻辑回归测试。</summary>
public sealed class DepartureIdleGuardTests
{
    private static readonly DateTime T0 = new(2026, 12, 27, 1, 0, 0, DateTimeKind.Local);
    private const string Key = "E0806BB88895";

    private static PresencePolicy Policy(int warnSec = 20, int countdownSec = 5, int idleLockSec = 30) => new(
        Enabled: true, Paused: false, AutoUnlock: true, AutoLock: true,
        RadioAvailable: true, RequireConnectedLink: true, StrictPairedOnly: true,
        UnlockRssiThreshold: -70, LockRssiThreshold: -85,
        FreshEvidenceWindowSec: 10, LinkGraceSec: 5, PokeFreshSec: 12,
        PresentConfirmCount: 1, AbsentConfirmCount: 2,
        LockGraceSec: 5, SignalLossTimeoutSec: 15, AutoLockCooldownSec: 10,
        ReconnectRetryCount: 1, ReconnectRetryIntervalSec: 1, ProbeTimeoutMs: 1500,
        DepartureWarningSec: warnSec, LockCountdownSec: countdownSec,
        UserIdleLockSec: idleLockSec);

    private static DeviceObservation Obs(bool connected) => new(
        Key: Key, Authorized: true, Paired: true, ConfigPaired: true,
        Connected: connected, Rssi: connected ? -55 : -127,
        LastSeen: connected ? T0 : T0.AddSeconds(-60),
        BleSeen: null, BleRssi: -127, PokeOkAt: null,
        LastConnectedAt: connected ? T0 : T0.AddSeconds(-20));

    private static PresenceTick Tick(PresencePolicy p, DateTime now, bool connected,
        int? idleSeconds = null, bool holdLockOnly = false, bool stillPresent = false) =>
        new(p, new[] { Obs(connected) }, false, stillPresent, now, idleSeconds, holdLockOnly);

    /// <summary>先建立 Present，再持续离场到倒计时最后一秒之前（下一轮即到 PendingLockAt）。</summary>
    private static PresenceMachineState DepartedAtLockMoment(PresencePolicy p, out DateTime lockMoment)
    {
        var state = PresenceStateMachine.Step(Tick(p, T0, connected: true), new PresenceMachineState()).Next;
        Assert.Equal(PresenceState.Present, state.State);
        DateTime signalAt = state.LastAnySignalAt;
        for (int sec = 1; sec < p.DepartureWarningSec + p.LockCountdownSec; sec++)
        {
            state = PresenceStateMachine.Step(
                Tick(p, T0.AddSeconds(sec), connected: false, idleSeconds: 30), state).Next;
        }
        lockMoment = T0.AddSeconds(p.DepartureWarningSec + p.LockCountdownSec);
        Assert.Equal(signalAt, state.LastAnySignalAt);
        Assert.Equal(PresenceState.Absent, state.State);
        Assert.Equal(lockMoment, state.PendingLockAt);
        Assert.True(state.DepartureWarning);
        Assert.Equal(default, state.LastAutoLock);
        return state;
    }

    [Fact]
    public void DefaultPolicy_Uses20Plus5And30SecondIdleThreshold()
    {
        var p = new PresencePolicy(
            true, false, true, true, true, true, true, -70, -85, 10, 5, 12, 1, 2, 5, 15, 10, 1, 1, 1500, 20, 5);
        Assert.Equal(20, p.DepartureWarningSec);
        Assert.Equal(5, p.LockCountdownSec);
        Assert.Equal(30, p.UserIdleLockSec);

        var state = PresenceStateMachine.Step(Tick(p, T0, connected: true), new PresenceMachineState());
        Assert.Equal(PresenceState.Present, state.Next.State);
        for (int sec = 1; sec <= 19; sec++)
        {
            var r = PresenceStateMachine.Step(Tick(p, T0.AddSeconds(sec), connected: false, idleSeconds: 30), state.Next);
            state = r;
            Assert.False(r.DepartureWarning);
            Assert.False(r.ShouldLock);
        }
        var warn = PresenceStateMachine.Step(Tick(p, T0.AddSeconds(20), connected: false, idleSeconds: 30), state.Next);
        Assert.True(warn.DepartureWarning);
        Assert.False(warn.ShouldLock);
        for (int sec = 21; sec <= 24; sec++)
        {
            var r = PresenceStateMachine.Step(Tick(p, T0.AddSeconds(sec), connected: false, idleSeconds: 30), warn.Next);
            warn = r;
            Assert.False(r.ShouldLock);
        }
        var locked = PresenceStateMachine.Step(Tick(p, T0.AddSeconds(25), connected: false, idleSeconds: 30), warn.Next);
        Assert.True(locked.ShouldLock);
        Assert.Equal("lock_idle", locked.LockDecision);
    }

    [Fact]
    public void UserActive_PostponesLockAndRechecksUntilIdle30Seconds()
    {
        var p = Policy();
        var state = DepartedAtLockMoment(p, out var t);

        var postponed = PresenceStateMachine.Step(Tick(p, t, false, idleSeconds: 12), state);
        Assert.False(postponed.ShouldLock);
        Assert.True(postponed.LockPostponed);
        Assert.Equal("postpone_idle", postponed.LockDecision);
        Assert.True(postponed.DepartureWarning);
        Assert.Equal(state.LastAutoLock, postponed.Next.LastAutoLock);
        Assert.NotEqual(default, postponed.Next.PendingLockAt);

        // 之后每秒持续复查：空闲 29 秒仍推迟，满 30 秒且手机仍不在才锁
        var r = postponed;
        for (int sec = 1; sec <= 4; sec++)
        {
            r = PresenceStateMachine.Step(Tick(p, t.AddSeconds(sec), false, idleSeconds: 29), r.Next);
            Assert.False(r.ShouldLock);
            Assert.True(r.LockPostponed);
        }
        var done = PresenceStateMachine.Step(Tick(p, t.AddSeconds(5), false, idleSeconds: 30), r.Next);
        Assert.True(done.ShouldLock);
        Assert.Equal("lock_idle", done.LockDecision);
        Assert.False(done.LockPostponed);
    }

    [Fact]
    public void IdleUnavailable_FallsBackToOriginalLockLogic()
    {
        var p = Policy();
        var state = DepartedAtLockMoment(p, out var t);
        var r = PresenceStateMachine.Step(Tick(p, t, false, idleSeconds: null), state);
        Assert.True(r.ShouldLock);
        Assert.False(r.LockPostponed);
        Assert.Equal("lock_idle_unknown", r.LockDecision);
    }

    [Fact]
    public void HoldLockOnly_PostponesWithoutTouchingUnlockEvidence()
    {
        var p = Policy();
        var state = DepartedAtLockMoment(p, out var t);

        var held = PresenceStateMachine.Step(Tick(p, t, false, idleSeconds: 30, holdLockOnly: true), state);
        Assert.False(held.ShouldLock);
        Assert.True(held.LockPostponed);
        Assert.Equal("postpone_uncached", held.LockDecision);
        Assert.Equal(PresenceState.Absent, held.Next.State);
        Assert.False(held.Confirmed);
        Assert.Equal("", held.ActiveKey);
        Assert.Equal(state.LastAnySignalAt, held.Next.LastAnySignalAt);
        Assert.True(held.DepartureWarning);

        // Uncached 证据失效后恢复正常锁屏，证明它只是「不锁屏」证据而非在场证据
        var locked = PresenceStateMachine.Step(
            Tick(p, t.AddSeconds(1), false, idleSeconds: 30, holdLockOnly: false), held.Next);
        Assert.True(locked.ShouldLock);
        Assert.Equal("lock_idle", locked.LockDecision);
    }

    [Fact]
    public void DeviceReturnsDuringPostpone_CancelsPendingLock()
    {
        var p = Policy();
        var state = DepartedAtLockMoment(p, out var t);
        var postponed = PresenceStateMachine.Step(Tick(p, t, false, idleSeconds: 5), state);
        Assert.True(postponed.LockPostponed);

        var returned = PresenceStateMachine.Step(Tick(p, t.AddSeconds(1), connected: true, idleSeconds: 5), postponed.Next);
        Assert.Equal(PresenceState.Present, returned.Next.State);
        Assert.True(returned.Confirmed);
        Assert.False(returned.ShouldLock);
        Assert.False(returned.LockPostponed);
        Assert.False(returned.DepartureWarning);
        Assert.Equal(default, returned.Next.PendingLockAt);
        Assert.Equal("cancel_device", returned.LockDecision);
    }

    [Fact]
    public void StillPresentDuringPostpone_CancelsViaRecheck()
    {
        var p = Policy();
        var state = DepartedAtLockMoment(p, out var t);
        var postponed = PresenceStateMachine.Step(Tick(p, t, false, idleSeconds: 5), state);
        var cancelled = PresenceStateMachine.Step(
            Tick(p, t.AddSeconds(1), false, idleSeconds: 5, stillPresent: true), postponed.Next);
        Assert.Equal(PresenceState.Present, cancelled.Next.State);
        Assert.False(cancelled.ShouldLock);
        Assert.Equal("cancel_recheck", cancelled.LockDecision);
    }
}
