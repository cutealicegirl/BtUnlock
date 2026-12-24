using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace BtUnlock.Services;

public static class SecureAcl
{
    private const int TokenUser = 1;
    private const int WTSActive = 0;
    private const int WTSConnected = 2;
    private const int WTSDisconnected = 1;

    /// <summary>当前进程用户 SID。</summary>
    private static SecurityIdentifier? CurrentUserSid()
    {
        try { return WindowsIdentity.GetCurrent().User; }
        catch { return null; }
    }

    /// <summary>当前活动控制台会话的用户 SID。</summary>
    private static SecurityIdentifier? InteractiveUserSid()
    {
        try
        {
            uint sid = WTSGetActiveConsoleSessionId();
            if (sid == uint.MaxValue) return null;
            return SidOfSession(sid);
        }
        catch { return null; }
    }

    /// <summary>枚举所有已登录会话（含活动、已连接、已断开的 RDP/控制台会话）的用户 SID。
    /// 开机阶段后台代理以 SYSTEM 运行，单靠 WTSGetActiveConsoleSessionId 可能拿不到桌面用户，
    /// 若据此收紧 ACL 会把桌面客户端锁在数据文件之外，导致配置读不到、授权设备显示为零。</summary>
    private static IEnumerable<SecurityIdentifier> LoggedOnUserSids()
    {
        var result = new List<SecurityIdentifier>();
        try
        {
            foreach (var sid in new[] { CurrentUserSid(), InteractiveUserSid() })
                if (sid != null) result.Add(sid);

            if (WTSEnumerateSessionsW(IntPtr.Zero, 0, 1, out IntPtr info, out int count))
            {
                try
                {
                    int stride = Marshal.SizeOf<WTS_SESSION_INFO>();
                    for (int i = 0; i < count; ++i)
                    {
                        var item = Marshal.PtrToStructure<WTS_SESSION_INFO>(IntPtr.Add(info, i * stride));
                        if (item.State != WTSActive && item.State != WTSConnected && item.State != WTSDisconnected)
                            continue;
                        var s = SidOfSession((uint)item.SessionId);
                        if (s != null) result.Add(s);
                    }
                }
                finally { WTSFreeMemory(info); }
            }
        }
        catch { }
        return result;
    }

    private static SecurityIdentifier? SidOfSession(uint sessionId)
    {
        if (!WTSQueryUserToken(sessionId, out IntPtr token) || token == IntPtr.Zero) return null;
        try
        {
            int len = 0;
            GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out len);
            if (len <= 0) return null;
            var buf = Marshal.AllocHGlobal(len);
            try
            {
                if (!GetTokenInformation(token, TokenUser, buf, len, out len)) return null;
                var tu = Marshal.PtrToStructure<TOKEN_USER>(buf);
                return tu.User.Sid != IntPtr.Zero ? new SecurityIdentifier(tu.User.Sid) : null;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        catch { return null; }
        finally { CloseHandle(token); }
    }

    private static bool ElevatedOrSystem()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return id.IsSystem || new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// <summary>始终允许 SYSTEM 与管理员，并保留所有已登录桌面用户以及目标对象原有 ACL 中已授权的 SID；
    /// 绝不因某一时刻会话令牌暂不可查询而把桌面用户从权限表中移除。</summary>
    private static IEnumerable<SecurityIdentifier> AllowedSids(FileSystemSecurity? existing = null)
    {
        var list = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null)
        };
        foreach (var sid in LoggedOnUserSids())
            if (!list.Any(s => s.Equals(sid))) list.Add(sid);
        if (existing != null)
        {
            try
            {
                foreach (FileSystemAccessRule rule in existing.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                {
                    if (rule.AccessControlType != AccessControlType.Allow) continue;
                    if (rule.IdentityReference is not SecurityIdentifier sid) continue;
                    if (!sid.IsAccountSid() && !sid.IsWellKnown(WellKnownSidType.BuiltinUsersSid)) continue;
                    if (!list.Any(s => s.Equals(sid))) list.Add(sid);
                }
            }
            catch { }
        }
        return list;
    }

    public static void ProtectFile(string path, Logger? log = null)
    {
        try
        {
            var fi = new FileInfo(path);
            var si = fi.Exists ? fi.GetAccessControl() : new FileSecurity();
            if (ElevatedOrSystem())
                si.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
            foreach (var sid in AllowedSids(si))
                si.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
            // 保留已继承的规则（true），避免把桌面用户继承来的读写权限一次性抹掉
            si.SetAccessRuleProtection(true, true);
            fi.SetAccessControl(si);
        }
        catch (Exception ex) { log?.Warn("设置文件权限失败：" + ex.Message); }
    }

    public static void ProtectDirectory(string path, Logger? log = null)
    {
        try
        {
            var di = new DirectoryInfo(path);
            if (!di.Exists) di.Create();
            var ds = di.GetAccessControl();
            if (ElevatedOrSystem())
                ds.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
            foreach (var sid in AllowedSids(ds))
                ds.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            ds.SetAccessRuleProtection(true, true);
            di.SetAccessControl(ds);
        }
        catch (Exception ex) { log?.Warn("设置目录权限失败：" + ex.Message); }
    }

    /// <summary>把当前所有已登录桌面用户的读写权限补回数据目录及其中所有文件（修复历史版本收紧权限后的锁死）。</summary>
    public static void EnsureCurrentUserAccess(string path, Logger? log = null)
    {
        try
        {
            var sids = LoggedOnUserSids().Distinct().ToList();
            if (sids.Count == 0) return;
            if (Directory.Exists(path))
            {
                var di = new DirectoryInfo(path);
                var ds = di.GetAccessControl();
                foreach (var sid in sids)
                    ds.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None, AccessControlType.Allow));
                di.SetAccessControl(ds);
                foreach (var file in di.GetFiles())
                {
                    try
                    {
                        var fs = file.GetAccessControl();
                        foreach (var sid in sids)
                            fs.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
                        file.SetAccessControl(fs);
                    }
                    catch (Exception ex) { log?.Warn($"补回文件访问权限失败（{file.Name}）：" + ex.Message); }
                }
            }
            else if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                var fs = fi.GetAccessControl();
                foreach (var sid in sids)
                    fs.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
                fi.SetAccessControl(fs);
            }
        }
        catch (Exception ex) { log?.Warn("补回当前用户访问权限失败：" + ex.Message); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SID_AND_ATTRIBUTES
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_USER
    {
        public SID_AND_ATTRIBUTES User;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WTS_SESSION_INFO
    {
        public int SessionId;
        public IntPtr pWinStationName;
        public int State;
    }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSEnumerateSessionsW(IntPtr hServer, int Reserved, int Version,
        out IntPtr ppSessionInfo, out int pCount);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass,
        IntPtr TokenInformation, int TokenInformationLength, out int ReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
