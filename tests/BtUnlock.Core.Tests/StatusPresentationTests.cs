using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

public class StatusPresentationTests
{
    [Theory]
    [InlineData(false, false, true, false, false, true, StatusLevel.Error)] // 蓝牙关闭最高优先级
    [InlineData(false, true, true, false, false, true, StatusLevel.Error)]
    [InlineData(true, true, true, false, false, true, StatusLevel.Paused)]  // 检测暂停
    [InlineData(true, false, false, true, false, true, StatusLevel.Error)]  // 未就绪优先于离场预警
    [InlineData(true, false, true, true, false, true, StatusLevel.Paused)]  // 离场预警=即将锁屏
    [InlineData(true, false, true, false, true, true, StatusLevel.Info)]    // 重连确认
    [InlineData(true, false, true, false, false, true, StatusLevel.Ok)]     // 在场且就绪=绿
    [InlineData(true, false, true, false, false, false, StatusLevel.Info)]  // 不在场=受保护蓝
    public void LevelOf_UsesSinglePriorityAcrossTrayAndMainStatus(
        bool radio, bool paused, bool ready, bool departing, bool reconnecting, bool present,
        StatusLevel expected)
    {
        Assert.Equal(expected, StatusPresentation.LevelOf(radio, paused, ready, departing, reconnecting, present));
    }

    [Fact]
    public void UnlockableOnlyOnLockScreen_DesktopIsLockable()
    {
        Assert.False(StatusPresentation.IsUnlockableContext(false));
        Assert.True(StatusPresentation.IsUnlockableContext(true));
        Assert.True(StatusPresentation.IsLockableOnDesktop(false, true, true));
        Assert.False(StatusPresentation.IsLockableOnDesktop(true, true, true));
        Assert.False(StatusPresentation.IsLockableOnDesktop(false, false, true));
        Assert.False(StatusPresentation.IsLockableOnDesktop(false, true, false));
    }

    [Theory]
    [InlineData(false, false, true, false)] // 桌面常驻：即使功能就绪、蓝牙可用也绝不运行原子计时
    [InlineData(true, false, true, true)]   // 锁屏识别中
    [InlineData(true, true, true, false)]   // 检测暂停
    [InlineData(true, false, false, false)] // 蓝牙关闭
    public void DetectionCycleOnlyAllowedOnLockScreen(
        bool lockScreenContext, bool paused, bool radioAvailable, bool expected)
    {
        Assert.Equal(expected,
            StatusPresentation.IsDetectionCycleAllowed(lockScreenContext, paused, radioAvailable));
    }
}
