using System.Runtime.InteropServices;

namespace BtUnlock.Services;

/// <summary>
/// 用户会话空闲时间读取（GetLastInputInfo）。
/// SYSTEM 会话 0 读取不到交互会话的输入队列，因此后台代理复用向用户会话启动进程的既有方式，
/// 拉起 BtUnlockAgent.exe --idle-seconds，以退出码回传空闲秒数（0..3599，255=读取失败）。
/// </summary>
public static class IdleProbe
{
    public const int FailureExitCode = 255;
    public const int MaxSeconds = 3599;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    /// <summary>当前进程所在会话的用户空闲秒数；查询失败返回 null。</summary>
    public static int? QueryIdleSeconds()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref lii)) return null;
        // dwTime 与 Environment.TickCount 均为 32 位毫秒，无符号差可正确处理 49.7 天回绕
        uint elapsed = unchecked((uint)Environment.TickCount - lii.dwTime);
        return (int)Math.Min(elapsed / 1000u, MaxSeconds);
    }

    /// <summary>仅 SYSTEM 后台代理调用：向未锁屏的交互用户会话查询空闲秒数；取不到返回 null。</summary>
    public static int? QueryUserSessionIdleSeconds(Logger? log)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "BtUnlockAgent.exe");
        if (!File.Exists(exe)) exe = Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return null;
        if (!SessionLocker.LaunchInUserSession(exe, "--idle-seconds", log, 3000, out int exitCode))
            return null;
        if (exitCode < 0 || exitCode >= FailureExitCode) return null;
        return exitCode;
    }
}
