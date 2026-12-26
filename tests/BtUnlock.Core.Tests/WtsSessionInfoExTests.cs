using System.Runtime.InteropServices;
using BtUnlock.Core;
using Xunit;

namespace BtUnlock.Core.Tests;

/// <summary>
/// WTSINFOEX_W 布局回归测试。
/// Windows SDK 中 WTSINFOEX_W.Level 后紧跟 Data 联合体；该联合体含 LARGE_INTEGER 成员，
/// 因此按 8 字节对齐：Level@0、填充@4、SessionId@8、SessionState@12、SessionFlags@16。
/// 旧实现误把 Data 当作 4 字节对齐，从偏移 12 读 SessionFlags（实际读到 SessionState=0），
/// 导致后台代理在桌面状态也判定「已锁定」，锁屏起点/终点边沿永不触发、识别耗时不更新。
/// </summary>
public sealed class WtsSessionInfoExTests
{
    [Fact]
    public void WtsUnion_IsEightByteAligned()
    {
        Assert.Equal(4, WtsSessionInfoEx.LevelOffset + sizeof(uint)); // 4 字节填充
        Assert.Equal(8, WtsSessionInfoEx.DataOffset);
        Assert.Equal(16, Marshal.SizeOf<WtsInfoExDataUnion>());
        Assert.Equal(0, WtsSessionInfoEx.DataOffset % 8);
        Assert.Equal(0, Marshal.SizeOf<WtsInfoExDataUnion>() % 8);
    }

    [Fact]
    public void Fields_AreAtExpectedOffsets()
    {
        Assert.Equal(0, WtsSessionInfoEx.LevelOffset);
        Assert.Equal(8, WtsSessionInfoEx.SessionIdOffset);
        Assert.Equal(12, WtsSessionInfoEx.SessionStateOffset);
        Assert.Equal(16, WtsSessionInfoEx.SessionFlagsOffset);
        Assert.Equal(20, WtsSessionInfoEx.RequiredBytes);
        Assert.True(WtsSessionInfoEx.RequiredBytes <= Marshal.SizeOf<WtsSessionInfoEx>());
    }

    [Fact]
    public void ReadSessionFlags_FromTwentyByteBuffer_MatchesUnionAlignment()
    {
        // 按真实 WTSINFOEX_W 布局构造恰好 20 字节的最小缓冲：
        // Level=1；4 字节填充=0xDEADBEEF；SessionId=3；SessionState=0(WTSActive)；SessionFlags=1(UNLOCK)
        var bytes = new byte[WtsSessionInfoEx.RequiredBytes];
        BitConverter.GetBytes(1u).CopyTo(bytes, WtsSessionInfoEx.LevelOffset);
        BitConverter.GetBytes(0xDEADBEEFu).CopyTo(bytes, 4);
        BitConverter.GetBytes(3u).CopyTo(bytes, WtsSessionInfoEx.SessionIdOffset);
        BitConverter.GetBytes(0).CopyTo(bytes, WtsSessionInfoEx.SessionStateOffset);
        BitConverter.GetBytes(WtsSessionLock.Unlock).CopyTo(bytes, WtsSessionInfoEx.SessionFlagsOffset);

        var ptr = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            int flags = Marshal.ReadInt32(ptr, WtsSessionInfoEx.SessionFlagsOffset);
            Assert.Equal(WtsSessionLock.Unlock, flags);
            Assert.False(WtsSessionLock.IsLocked(flags));
            // 旧布局在偏移 12 读到的是 SessionState=0，恒定误判为已锁定
            Assert.Equal(0, Marshal.ReadInt32(ptr, 12));
            Assert.True(WtsSessionLock.IsLocked(Marshal.ReadInt32(ptr, 12)));
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }

    [Theory]
    [InlineData(WtsSessionLock.Unlock, false)]
    [InlineData(WtsSessionLock.Lock, true)]
    [InlineData(WtsSessionLock.Unknown, true)]
    [InlineData(999, true)]
    public void SessionFlags_FailClosed(int flags, bool expectedLocked) =>
        Assert.Equal(expectedLocked, WtsSessionLock.IsLocked(flags));
}
