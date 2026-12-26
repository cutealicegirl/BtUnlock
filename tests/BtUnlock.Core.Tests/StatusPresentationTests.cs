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

    [Theory]
    [InlineData(false, true, StatusLevel.Ok, "sys_desktop_lockable")]
    [InlineData(false, false, StatusLevel.Info, "sys_desktop_not_lockable")]
    [InlineData(true, true, StatusLevel.Ok, "sys_lockscreen_unlockable")]
    [InlineData(true, false, StatusLevel.Info, "sys_lockscreen_not_unlockable")]
    public void FourSystemStates_MapToTitleAndLevel(
        bool locked, bool capability, StatusLevel level, string titleKey)
    {
        var state = StatusPresentation.StateOf(locked,
            !locked && capability, locked && capability);
        Assert.Equal(titleKey, StatusPresentation.TitleKeyFor(state));
        Assert.Equal(level, StatusPresentation.LevelOf(true, false, true, false, false, capability));
    }

    [Theory]
    [InlineData(true, false, true, true, false, false, true)]  // 正常在场可锁定
    [InlineData(true, false, false, true, false, false, false)] // 未就绪不可锁定
    [InlineData(true, true, true, true, false, false, false)] // 暂停不可锁定
    [InlineData(false, false, true, true, false, false, false)] // 蓝牙关闭不可锁定
    [InlineData(true, false, true, false, false, false, false)] // 不在场不可锁定
    [InlineData(true, false, true, true, true, false, false)]   // 离场预警不可锁定
    [InlineData(true, false, true, true, false, true, false)]   // 重连确认不可锁定
    public void IsDesktopLockable_RequiresAllCapabilitiesAndNoAnomaly(
        bool radio, bool paused, bool ready, bool present, bool departing, bool reconnecting, bool expected)
    {
        Assert.Equal(expected,
            StatusPresentation.IsDesktopLockable(radio, paused, ready, present, departing, reconnecting));
    }
}
