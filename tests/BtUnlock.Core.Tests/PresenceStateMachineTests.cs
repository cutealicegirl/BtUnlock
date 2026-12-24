using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

public sealed class PresenceStateMachineTests
{
    private static readonly DateTime T0 = new(2026, 12, 25, 4, 0, 0, DateTimeKind.Local);

    private static PresencePolicy Policy(bool requireConnected = true, bool enabled = true,
        bool paused = false, bool radio = true, bool autoLock = true, int absentConfirm = 2,
        int lockGrace = 5, int cooldown = 10) => new(
        Enabled: enabled, Paused: paused, AutoUnlock: true, AutoLock: autoLock,
        RadioAvailable: radio, RequireConnectedLink: requireConnected,
        StrictPairedOnly: true, UnlockRssiThreshold: -70, LockRssiThreshold: -85,
        FreshEvidenceWindowSec: 10, LinkGraceSec: 4, PokeFreshSec: 12,
        PresentConfirmCount: 1, AbsentConfirmCount: absentConfirm,
        LockGraceSec: lockGrace, SignalLossTimeoutSec: 15, AutoLockCooldownSec: cooldown,
        ReconnectRetryCount: 1, ReconnectRetryIntervalSec: 1, ProbeTimeoutMs: 1500);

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
    public void RequireConnectedLink_PokeCacheAndLinkGrace_NeverConfirmPresent()
    {
        var p = Policy(requireConnected: true);
        var obs = Obs(paired: true, connected: false, rssi: -127,
            poke: T0, lastConnected: T0.AddSeconds(-1));
        var r = PresenceStateMachine.Step(Tick(p, new[] { obs }, T0), new PresenceMachineState());
        Assert.False(r.Confirmed);
        Assert.NotEqual(PresenceState.Present, r.Next.State);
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
}
