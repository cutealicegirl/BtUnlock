using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace BtUnlock.Services;

public static class SecureAcl
{
    private const int TokenUser = 1;

    /// <summary>
    /// 当前进程用户 SID。
    /// 注意：后台代理以 SYSTEM 运行时，它不等于桌面登录用户，必须另外解析活动控制台会话的用户 SID，
    /// 否则 SYSTEM 收紧权限后，普通权限运行的桌面客户端会失去 config.json 的读写权限。
    /// </summary>
    private static SecurityIdentifier? CurrentUserSid()
    {
        try { return WindowsIdentity.GetCurrent().User; }
        catch { return null; }
    }

    private static SecurityIdentifier? InteractiveUserSid()
    {
        try
        {
            uint sid = WTSGetActiveConsoleSessionId();
            if (sid == uint.MaxValue) return null;
            if (!WTSQueryUserToken(sid, out IntPtr token) || token == IntPtr.Zero) return null;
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
            finally { CloseHandle(token); }
        }
        catch { return null; }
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

    private static IEnumerable<SecurityIdentifier> AllowedSids()
    {
        var list = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null)
        };
        foreach (var sid in new[] { CurrentUserSid(), InteractiveUserSid() })
        {
            if (sid != null && !list.Any(s => s.Equals(sid)))
                list.Add(sid);
        }
        return list;
    }

    public static void ProtectFile(string path, Logger? log = null)
    {
        try
        {
            var si = new FileSecurity();
            if (ElevatedOrSystem())
                si.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
            foreach (var sid in AllowedSids())
                si.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, AccessControlType.Allow));
            si.SetAccessRuleProtection(true, false);
            new FileInfo(path).SetAccessControl(si);
        }
        catch (Exception ex) { log?.Warn("设置文件权限失败：" + ex.Message); }
    }

    public static void ProtectDirectory(string path, Logger? log = null)
    {
        try
        {
            var di = new DirectoryInfo(path);
            if (!di.Exists) di.Create();
            var ds = new DirectorySecurity();
            if (ElevatedOrSystem())
                ds.SetOwner(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
            foreach (var sid in AllowedSids())
                ds.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            ds.SetAccessRuleProtection(true, false);
            di.SetAccessControl(ds);
        }
        catch (Exception ex) { log?.Warn("设置目录权限失败：" + ex.Message); }
    }

    /// <summary>把当前用户与交互桌面用户的读写权限补回数据目录及其中所有文件（修复历史版本收紧权限后的锁死）。</summary>
    public static void EnsureCurrentUserAccess(string path, Logger? log = null)
    {
        try
        {
            var sids = new[] { CurrentUserSid(), InteractiveUserSid() }
                .Where(s => s != null).Cast<SecurityIdentifier>().Distinct().ToList();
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

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr phToken);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr TokenHandle, int TokenInformationClass,
        IntPtr TokenInformation, int TokenInformationLength, out int ReturnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
