using System.Runtime.InteropServices;

namespace BtUnlock.Core;

/// <summary>WTSINFOEX_LEVEL1_W 的前缀：SessionId / SessionState / SessionFlags。</summary>
[StructLayout(LayoutKind.Sequential)]
public struct WtsInfoExLevel1Prefix
{
    public uint SessionId;
    public int SessionState;
    public int SessionFlags;
}

/// <summary>
/// WTSINFOEX_W 中的 Data 联合体前缀。Windows SDK 的 Data 联合体成员
/// （WTSINFOEX_LEVEL1_W / WTSINFOEX_LEVEL_A）含 LARGE_INTEGER，故联合体按 8 字节对齐；
/// 这里用 8 字节锚点复现该对齐，长度按 8 字节对齐后为 16 字节（前 12 字节覆盖所需三个字段）。
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 16)]
public struct WtsInfoExDataUnion
{
    [FieldOffset(0)] public ulong AlignmentAnchor;
    [FieldOffset(0)] public WtsInfoExLevel1Prefix Level1;
}

/// <summary>
/// WTSINFOEX_W（WTSQuerySessionInformationW，WTSSessionInfoEx = 25）前缀布局：
/// Level@0、4 字节填充、Data@8 → SessionId@8、SessionState@12、SessionFlags@16。
/// 读取 SessionFlags 所需的最小返回字节数为 20（偏移 16 + 4 字节）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct WtsSessionInfoEx
{
    public uint Level;
    public WtsInfoExDataUnion Data;

    public static int LevelOffset => (int)Marshal.OffsetOf<WtsSessionInfoEx>(nameof(Level));
    public static int DataOffset => (int)Marshal.OffsetOf<WtsSessionInfoEx>(nameof(Data));
    public static int SessionIdOffset =>
        DataOffset + (int)Marshal.OffsetOf<WtsInfoExLevel1Prefix>(nameof(WtsInfoExLevel1Prefix.SessionId));
    public static int SessionStateOffset =>
        DataOffset + (int)Marshal.OffsetOf<WtsInfoExLevel1Prefix>(nameof(WtsInfoExLevel1Prefix.SessionState));
    public static int SessionFlagsOffset =>
        DataOffset + (int)Marshal.OffsetOf<WtsInfoExLevel1Prefix>(nameof(WtsInfoExLevel1Prefix.SessionFlags));
    public static int RequiredBytes => SessionFlagsOffset + sizeof(int);
}
