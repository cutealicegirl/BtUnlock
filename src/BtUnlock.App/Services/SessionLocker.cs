using System.Diagnostics;
using BtUnlock.Core;
using System.Runtime.InteropServices;
using System.Text;

namespace BtUnlock.Services;

/// <summary>
/// 跨会话锁屏：桌面客户端运行在用户会话中，直接调用 LockWorkStation 即可；
/// 后台代理运行在 SYSTEM 的会话 0 中，必须把锁屏动作投递到用户所在的交互会话。
/// </summary>
public static class SessionLocker
{
    private const int WTSActive = 0;
    private const uint TOKEN_ALL_ACCESS = 0xF01FF;
    private const int SecurityImpersonation = 2;
    private const int TokenPrimary = 1;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int UOI_NAME = 2;
    private static DateTime _lastInteractiveLockRequest = DateTime.MinValue;
    // 会话锁定状态缓存（200ms TTL，与锁屏边沿检测 250ms 同频）：杜绝每轮枚举进程，
    // 同时保证 3~5 秒短锁屏周期不会因缓存滞后而整个漏掉识别计时样本。
    // 源为 WTS 会话枚举 + WTSSessionInfoEx.SessionFlags，而非 Process.GetProcessesByName("LogonUI")。
    private static readonly SessionLockCache _lockCache = new(TimeSpan.FromMilliseconds(200), QueryLockedState);
    private static readonly object _sessionsLock = new();
    private static List<int> _cachedSessions = new();
    private static DateTime _sessionsUpdatedAt = DateTime.MinValue;

    private static bool QueryLockedState()
    {
        if (IsInteractiveUserSession())
            return IsInteractiveDesktopLocked();
        var sessions = GetTargetSessions();
        if (sessions.Count == 0) return true;
        return sessions.All(IsSessionLockedInSession);
    }



    /// <summary>是否是普通桌面会话中的交互进程（用于区分客户端与 SYSTEM 后台代理）。</summary>
    public static bool IsInteractiveUserSession()
    {
        try
        {
            return Environment.UserInteractive && Process.GetCurrentProcess().SessionId != 0;
        }
        catch
        {
            return Environment.UserInteractive;
        }
    }

    /// <summary>
    /// 目标会话是否已处于锁屏/登录界面（或根本没有可锁的会话）。
    /// 后台代理里不能用 SystemInformation.UserInteractive（会话 0 永远是 false），
    /// 改用 WTS WTSSessionInfoEx.SessionFlags 判断，结果缓存 200ms；不枚举进程。
    /// </summary>
    public static bool IsSessionLockedOrUnavailable() => _lockCache.IsLocked(DateTime.Now);

    /// <summary>
    /// 判断当前交互桌面是否已切换到 Winlogon（锁屏）。
    /// 用原生 OpenInputDesktop 代替 WinForms SystemInformation，避免后台线程首次触发 WinForms SystemEvents 造成死锁。
    /// </summary>
    private static bool IsInteractiveDesktopLocked()
    {
        IntPtr desktop = OpenInputDesktop(0, false, 0x0001); // DESKTOP_READOBJECTS
        if (desktop == IntPtr.Zero) return true;
        try
        {
            var name = new StringBuilder(128);
            if (GetUserObjectInformationW(desktop, UOI_NAME, name, (uint)name.Capacity, out _))
                return !name.ToString().Equals("default", StringComparison.OrdinalIgnoreCase);
            return false;
        }
        catch { return false; }
        finally { CloseDesktop(desktop); }
    }

    /// <summary>
    /// 前台程序发起锁屏：必须用独立进程调用 rundll32 user32.dll,LockWorkStation，
    /// 且立即返回、不等待。直接在 WPF UI 线程 P/Invoke LockWorkStation 会与桌面切换的
    /// 消息同步互相等待，导致程序「未响应」卡死。
    /// </summary>
    public static bool RequestInteractiveLock(Logger? log = null)
    {
        var now = DateTime.Now;
        if ((now - _lastInteractiveLockRequest).TotalSeconds < 2)
            return true; // 防连点重复发起
        _lastInteractiveLockRequest = now;

        try
        {
            var rundll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "rundll32.exe");
            var psi = new ProcessStartInfo
            {
                FileName = rundll,
                Arguments = "user32.dll,LockWorkStation",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                log?.Info("已向系统发送锁屏请求");
                return true;
            }
        }
        catch (Exception ex)
        {
            log?.Warn("独立进程锁屏失败，改用后台线程：" + ex.Message);
        }
        // 兜底：至少不要在 UI 线程上同步等待
        _ = Task.Run(() =>
        {
            try { LockWorkStation(); } catch { }
        });
        return true;
    }

    /// <summary>锁住用户正在使用的会话；成功（或目标已锁）返回 true。</summary>
    public static bool LockWorkstation(Logger? log = null)
    {
        if (IsInteractiveUserSession())
            return RequestInteractiveLock(log);

        bool anyOk = false;
        var sessions = GetTargetSessions();
        if (sessions.Count == 0)
        {
            log?.Info("自动锁屏跳过：当前没有已登录的活动会话");
            return false;
        }
        foreach (int sid in sessions)
        {
            if (IsSessionLockedInSession(sid))
            {
                log?.Info($"自动锁屏跳过：会话 {sid} 已处于锁屏界面");
                anyOk = true;
                continue;
            }
            if (LockSessionFromService(sid, log))
            {
                anyOk = true;
                log?.Info($"已向会话 {sid} 投递锁屏命令");
            }
        }
        return anyOk;
    }

    /// <summary>找到需要锁屏的活动用户会话：只取真正处于 Active 的会话，优先控制台会话。</summary>
    private static List<int> GetTargetSessions()
    {
        var now = DateTime.Now;
        lock (_sessionsLock)
        {
            if (_sessionsUpdatedAt != DateTime.MinValue && now - _sessionsUpdatedAt < TimeSpan.FromMilliseconds(200))
                return new List<int>(_cachedSessions);
        }
        var list = EnumerateTargetSessions();
        lock (_sessionsLock)
        {
            _cachedSessions = list;
            _sessionsUpdatedAt = now;
        }
        return new List<int>(list);
    }

    private static List<int> EnumerateTargetSessions()
    {
        var result = new List<int>();
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out buffer, out int count))
                return result;
            int stride = Marshal.SizeOf<WTS_SESSION_INFO>();
            for (int i = 0; i < count; i++)
            {
                var info = Marshal.PtrToStructure<WTS_SESSION_INFO>(IntPtr.Add(buffer, i * stride));
                if (info.SessionId > 0 && info.State == WTSActive)
                    result.Add(info.SessionId);
            }
        }
        catch { }
        finally
        {
            if (buffer != IntPtr.Zero) WTSFreeMemory(buffer);
        }
        // 控制台会话只有在确实是 Active 时才优先；RDP / 快速用户切换时避免锁错断开的控制台会话
        int console = (int)WTSGetActiveConsoleSessionId();
        if (console > 0 && console != int.MaxValue && result.Contains(console))
        {
            result.Remove(console);
            result.Insert(0, console);
        }
        return result;
    }

    /// <summary>
    /// 通过 WTS 官方扩展会话信息判断目标会话是否已锁定（WTSSessionInfoEx.SessionFlags）：
    /// WTS_SESSIONSTATE_UNLOCK(1)=未锁，LOCK(0)/UNKNOWN(-1)=已锁。
    /// 不模拟令牌、不打开桌面、不枚举进程；在会话 0 的 SYSTEM 服务中也能准确读取交互会话状态。
    /// 查询失败时保守返回 true（按已锁定处理，不放宽任何锁屏条件）。
    /// </summary>
    private static bool IsSessionLockedInSession(int sessionId)
    {
        IntPtr buffer = IntPtr.Zero;
        try
        {
            if (!WTSQuerySessionInformationW(IntPtr.Zero, (uint)sessionId, 25 /* WTSSessionInfoEx */,
                    out buffer, out uint bytes) ||
                buffer == IntPtr.Zero || bytes < WtsSessionInfoEx.RequiredBytes)
                return true;
            // 只读取实际需要的 SessionFlags（偏移 16），按最小返回长度 20 字节校验，不整结构拷贝
            int flags = Marshal.ReadInt32(buffer, WtsSessionInfoEx.SessionFlagsOffset);
            // Windows 8 起 LOCK=0 / UNLOCK=1 不再反转；仅 UNLOCK 明确表示会话未锁定
            return WtsSessionLock.IsLocked(flags);
        }
        catch { return true; }
        finally
        {
            if (buffer != IntPtr.Zero) WTSFreeMemory(buffer);
        }
    }

    /// <summary>以 SYSTEM 身份向指定用户会话启动 rundll32 user32.dll,LockWorkStation。</summary>
    private static bool LockSessionFromService(int sessionId, Logger? log)
    {
        if (!WTSQueryUserToken((uint)sessionId, out IntPtr userToken))
        {
            log?.Warn($"WTSQueryUserToken(session={sessionId}) 失败 err={Marshal.GetLastWin32Error()}");
            return false;
        }

        IntPtr primaryToken = IntPtr.Zero;
        try
        {
            if (!DuplicateTokenEx(userToken, TOKEN_ALL_ACCESS, IntPtr.Zero,
                    SecurityImpersonation, TokenPrimary, out primaryToken))
            {
                log?.Warn($"DuplicateTokenEx 失败 err={Marshal.GetLastWin32Error()}");
                return false;
            }

            string rundll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "rundll32.exe");
            string cmdLine = $"\"{rundll}\" user32.dll,LockWorkStation";

            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = @"winsta0\default"
            };

            if (!CreateProcessAsUserW(primaryToken, rundll, cmdLine,
                    IntPtr.Zero, IntPtr.Zero, false, CREATE_NO_WINDOW,
                    IntPtr.Zero, null, ref si, out PROCESS_INFORMATION pi))
            {
                log?.Warn($"CreateProcessAsUser(session={sessionId}) 失败 err={Marshal.GetLastWin32Error()}");
                return false;
            }

            try
            {
                const uint WAIT_OBJECT_0 = 0x00000000;
                const uint WAIT_TIMEOUT = 0x00000102;
                uint wait = WaitForSingleObject(pi.hProcess, 3000);
                uint exitCode = GetExitCodeProcess(pi.hProcess, out uint code) ? code : 0xFFFFFFFF;
                if (wait == WAIT_TIMEOUT)
                {
                    // 锁屏进程未及时退出：以目标会话输入桌面是否已切换为锁屏桌面作为实际成功依据
                    bool locked = IsSessionLockedInSession(sessionId);
                    log?.Warn($"会话 {sessionId} 锁屏进程超时，目标已锁屏={locked}");
                    return locked;
                }
                if (wait != WAIT_OBJECT_0 || exitCode != 0)
                {
                    log?.Warn($"会话 {sessionId} 锁屏未确认成功：wait={wait} exitCode={exitCode}");
                    return false;
                }
                return true;
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            }
        }
        catch (Exception ex)
        {
            log?.Warn($"向会话 {sessionId} 投递锁屏异常：{ex.Message}");
            return false;
        }
        finally
        {
            if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
            CloseHandle(userToken);
        }
    }

    /// <summary>
    /// 以 SYSTEM 身份在已登录的交互用户会话中启动隐藏子进程（复用 WTSQueryUserToken / CreateProcessAsUserW，
    /// 供 GetLastInputInfo 空闲探测等在用户会话中运行的轻量子进程使用）。
    /// 仅投递到未锁屏的 Active 会话；waitMs 内退出时通过 exitCode 回传结果，超时则 exitCode 保持 -1。
    /// </summary>
    public static bool LaunchInUserSession(string exePath, string arguments, Logger? log,
        int waitMs, out int exitCode)
    {
        exitCode = -1;
        foreach (int sid in GetTargetSessions())
        {
            if (IsSessionLockedInSession(sid)) continue;
            if (LaunchInSession(sid, exePath, arguments, log, waitMs, out exitCode)) return true;
        }
        return false;
    }

    private static bool LaunchInSession(int sessionId, string exePath, string arguments,
        Logger? log, int waitMs, out int exitCode)
    {
        exitCode = -1;
        if (!WTSQueryUserToken((uint)sessionId, out IntPtr userToken))
        {
            log?.Warn($"WTSQueryUserToken(session={sessionId}) 失败 err={Marshal.GetLastWin32Error()}");
            return false;
        }

        IntPtr primaryToken = IntPtr.Zero;
        IntPtr env = IntPtr.Zero;
        try
        {
            if (!DuplicateTokenEx(userToken, TOKEN_ALL_ACCESS, IntPtr.Zero,
                    SecurityImpersonation, TokenPrimary, out primaryToken))
            {
                log?.Warn($"DuplicateTokenEx 失败 err={Marshal.GetLastWin32Error()}");
                return false;
            }
            if (!CreateEnvironmentBlock(out env, primaryToken, false))
            {
                log?.Warn($"CreateEnvironmentBlock 失败 err={Marshal.GetLastWin32Error()}");
                return false;
            }

            string cmdLine = $"\"{exePath}\" {arguments}";
            var si = new STARTUPINFO
            {
                cb = Marshal.SizeOf<STARTUPINFO>(),
                lpDesktop = @"winsta0\default"
            };
            if (!CreateProcessAsUserW(primaryToken, exePath, cmdLine,
                    IntPtr.Zero, IntPtr.Zero, false, CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT,
                    env, null, ref si, out PROCESS_INFORMATION pi))
            {
                log?.Warn($"CreateProcessAsUser(session={sessionId}) 启动子进程失败 err={Marshal.GetLastWin32Error()}");
                return false;
            }
            try
            {
                const uint WAIT_OBJECT_0 = 0x00000000;
                uint wait = WaitForSingleObject(pi.hProcess, (uint)Math.Max(0, waitMs));
                if (wait == WAIT_OBJECT_0 && GetExitCodeProcess(pi.hProcess, out uint code))
                    exitCode = unchecked((int)code);
            }
            finally
            {
                if (pi.hThread != IntPtr.Zero) CloseHandle(pi.hThread);
                if (pi.hProcess != IntPtr.Zero) CloseHandle(pi.hProcess);
            }
            return true;
        }
        catch (Exception ex)
        {
            log?.Warn($"向会话 {sessionId} 启动子进程异常：{ex.Message}");
            return false;
        }
        finally
        {
            if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            if (primaryToken != IntPtr.Zero) CloseHandle(primaryToken);
            CloseHandle(userToken);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public int SessionId;
        [MarshalAs(UnmanagedType.LPWStr)] public string pWinStationName;
        public int State;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool LockWorkStation();

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformationW(IntPtr hServer, uint sessionId,
        uint wtsInfoClass, out IntPtr ppBuffer, out uint pBytesReturned);

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr hServer, int reserved, int version,
        out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess,
        IntPtr lpTokenAttributes, int impersonationLevel, int tokenType, out IntPtr phNewToken);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUserW(IntPtr hToken, string? lpApplicationName,
        string? lpCommandLine, IntPtr lpProcessAttributes, IntPtr lpThreadAttributes,
        bool bInheritHandles, uint dwCreationFlags, IntPtr lpEnvironment, string? lpCurrentDirectory,
        ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(IntPtr hProcess, out uint lpExitCode);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr OpenInputDesktop(uint dwFlags, bool fInherit, uint dwDesiredAccess);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr hDesktop);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetUserObjectInformationW(IntPtr hObj, int nIndex,
        StringBuilder pvInfo, uint nLength, out uint lpnLengthNeeded);
}
