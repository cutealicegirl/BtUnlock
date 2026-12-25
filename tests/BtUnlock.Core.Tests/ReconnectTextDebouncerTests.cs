using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

public sealed class ReconnectTextDebouncerTests
{
    private static readonly DateTime T0 = new(2026, 12, 26, 0, 0, 0, DateTimeKind.Local);

    [Fact]
    public void ShortBlip_NeverShowsReconnectText()
    {
        var d = new ReconnectTextDebouncer();
        Assert.False(d.Step(true, T0));
        Assert.False(d.Step(true, T0.AddSeconds(2.9)));
        Assert.False(d.Step(false, T0.AddSeconds(3.0)));
        Assert.False(d.Visible);
    }

    [Fact]
    public void ContinuousReconnect_ShowsAfter3Seconds_AndHoldsAtLeast2Seconds()
    {
        var d = new ReconnectTextDebouncer();
        for (int i = 0; i <= 29; i++)
            Assert.False(d.Step(true, T0.AddMilliseconds(i * 100)));
        Assert.True(d.Step(true, T0.AddSeconds(3.0)));
        Assert.True(d.Visible);

        // 显示后立刻恢复连接，但 2 秒内仍保持文案不闪
        Assert.True(d.Step(false, T0.AddSeconds(3.1)));
        Assert.True(d.Step(false, T0.AddSeconds(4.9)));
        Assert.False(d.Step(false, T0.AddSeconds(5.0)));
        Assert.False(d.Visible);
    }

    [Fact]
    public void Reset_ClearsPendingAndVisibleState()
    {
        var d = new ReconnectTextDebouncer();
        d.Step(true, T0.AddSeconds(1));
        d.Reset();
        Assert.False(d.Step(true, T0.AddSeconds(2)));
        Assert.False(d.Step(false, T0.AddSeconds(2.5)));
    }
}
