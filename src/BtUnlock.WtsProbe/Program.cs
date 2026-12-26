using System.Diagnostics;
using System.Runtime.InteropServices;
using BtUnlock.Core;

namespace BtUnlock.WtsProbe;

/// <summary>
/// 只读诊断：通过 WTSQuerySessionInformationW(WTSSessionInfoEx=25) 打印每个会话的
/// SessionState 与 SessionFlags，供分别在「解锁进入桌面」与「锁屏 / 登录界面」核对。
/// 不写任何文件、不修改注册表或服务、不触发锁屏/解锁。
///
/// 用法：
///   BtUnlock.WtsProbe.exe                 单次打印当前所有会话状态
///   BtUnlock.WtsProbe.exe --watch 60       持续 60 秒，状态变化时打印（适合先运行再锁屏）
///   BtUnlock.WtsProbe.exe --interval 500   指定轮询间隔（毫秒，默认 1000）
/// </summary>
internal static class Program
{
    private const int WTSActive = 0;
    private const uint WTSSessionInfoEx = 25;

    private static int Main(string[] args)
    {
        int watchSeconds = 0;
        int intervalMs = 1000;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--watch" && i + 1 < args.Length && int.TryParse(args[++i], out var w))
                watchSeconds = Math.Max(1, Math.Min(600, w));
            else if (args[i] == "--interval" && i + 1 < args.Length && int.TryParse(args[++i], out var m))
                intervalMs = Math.Max(100, Math.Min(5000, m));
            else
            {
                Console.WriteLine("用法: BtUnlock.WtsProbe.exe [--watch <秒>] [--interval <毫秒>]");
                return 2;
            }
        }

        int currentSession = Process.GetCurrentProcess().SessionId;
        uint consoleSession = WTSGetActiveConsoleSessionId();
        Console.WriteLine("BtUnlock WTS 只读诊断 (v7.4.0)");
        Console.WriteLine($"当前进程会话={currentSession}  控制台会话={consoleSession}");
        Console.WriteLine($"WTSINFOEX_W 偏移: Level={WtsSessionInfoEx.LevelOffset}, " +
                          $"Data={WtsSessionInfoEx.DataOffset}, " +
                          $"SessionId={WtsSessionInfoEx.SessionIdOffset}, " +
                          $"SessionState={WtsSessionInfoEx.SessionStateOffset}, " +
                          $"SessionFlags={WtsSessionInfoEx.SessionFlagsOffset}, " +
                          $"最小返回字节={WtsSessionInfoEx.RequiredBytes}");
        Console.WriteLine("SessionFlags: 1=UNLOCK(未锁), 0=LOCK(已锁), -1=UNKNOWN(按已锁处理)");
        Console.WriteLine();

        string? lastSnapshot = null;
        var sw = Stopwatch.StartNew();
        do
        {
            string snapshot = Render(currentSession, consoleSession);
            if (snapshot != lastSnapshot)
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}]");
                Console.Write(snapshot);
                lastSnapshot = snapshot;
            }
            if (watchSeconds <= 0) break;
            if (sw.Elapsed.TotalSeconds >= watchSeconds) break;
            Thread.Sleep(intervalMs);
        } while (true);
        return 0;
    }

    private static string Render(int currentSession, uint consoleSession)
    {
        var sb = new System.Text.StringBuilder();
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out buffer, out int count))
                return $"WTSEnumerateSessionsW 失败 err={Marshal.GetLastWin32Error()}\n";
            int stride = Marshal.SizeOf<WTS_SESSION_INFO>();
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(IntPtr.Add(buffer, i * stride));
                string tag = info.SessionId == currentSession ? " <== 当前进程会话" : "";
                if (info.SessionId == consoleSession) tag += " [控制台]";
                sb.Append($"会话 {info.SessionId}: WTSConnectState={info.State}({StateName(info.State)}){tag}\n");

                IntPtr ex = IntPtr.Zero;
                try
                {
                    if (!WTSQuerySessionInformationW(IntPtr.Zero, (uint)info.SessionId, WTSSessionInfoEx,
                            out ex, out uint bytes))
                    {
                        sb.Append($"    WTSSessionInfoEx 查询失败 err={Marshal.GetLastWin32Error()} => 按已锁定处理\n");
                        continue;
                    }
                    if (ex == IntPtr.Zero || bytes < WtsSessionInfoEx.RequiredBytes)
                    {
                        sb.Append($"    返回字节不足: {bytes} < {WtsSessionInfoEx.RequiredBytes} => 按已锁定处理\n");
                        continue;
                    }
                    uint level = (uint)Marshal.ReadInt32(ex, WtsSessionInfoEx.LevelOffset);
                    uint sessionId = (uint)Marshal.ReadInt32(ex, WtsSessionInfoEx.SessionIdOffset);
                    int state = Marshal.ReadInt32(ex, WtsSessionInfoEx.SessionStateOffset);
                    int flags = Marshal.ReadInt32(ex, WtsSessionInfoEx.SessionFlagsOffset);
                    sb.Append($"    Level={level}  SessionId={sessionId}  " +
                              $"SessionState={state}({StateName(state)})  " +
                              $"SessionFlags={flags}({FlagsName(flags)})  " +
                              $"IsLocked={WtsSessionLock.IsLocked(flags)}  bytes={bytes}\n");
                }
                finally { if (ex != IntPtr.Zero) WTSFreeMemory(ex); }
            }
        }
        finally { if (buffer != IntPtr.Zero) WTSFreeMemory(buffer); }
        return sb.ToString();
    }

    private static string StateName(int state) => state switch
    {
        0 => "WTSActive",
        1 => "WTSConnected",
        2 => "WTSConnectQuery",
        3 => "WTSShadow",
        4 => "WTSDisconnected",
        5 => "WTSIdle",
        6 => "WTSListen",
        7 => "WTSReset",
        8 => "WTSDown",
        9 => "WTSInit",
        _ => "Unknown"
    };

    private static string FlagsName(int flags) => flags switch
    {
        WtsSessionLock.Unlock => "WTS_SESSIONSTATE_UNLOCK",
        WtsSessionLock.Lock => "WTS_SESSIONSTATE_LOCK",
        WtsSessionLock.Unknown => "WTS_SESSIONSTATE_UNKNOWN",
        _ => "Unknown"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public int SessionId;
        [MarshalAs(UnmanagedType.LPWStr)] public string pWinStationName;
        public int State;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr hServer, uint sessionId,
        uint wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr hServer, int reserved, int version,
        out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);
}
