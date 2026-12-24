using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace BtUnlock.Services;

/// <summary>
/// 仅允许 SYSTEM 与 Administrators 访问 %ProgramData%\BtUnlock。
/// 禁用继承（不保留继承规则）并清除所有既有的 Allow/Deny 规则，
/// 确保历史版本授予登录用户、Users 或其他账户的权限不会残留。
/// 本软件仅限个人电脑，客户端带 requireAdministrator 清单，因此管理员与 SYSTEM 均可读写受保护数据。
/// </summary>
public static class SecureAcl
{
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdministratorsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    public static void ProtectDirectory(string path, Logger? log = null)
    {
        try
        {
            EnablePrivilege("SeTakeOwnershipPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            var di = new DirectoryInfo(path);
            if (!di.Exists) di.Create();
            var ds = di.GetAccessControl(AccessControlSections.All);
            ds.SetOwner(AdministratorsSid);
            ds.SetAccessRuleProtection(true, false);
            ClearRules(ds);
            AddAllowed(ds, isDirectory: true);
            di.SetAccessControl(ds);
            // 子目录与文件逐一清 ACL：禁用继承并移除历史授权后，旧文件不会保留可访问的 SID
            foreach (var file in di.GetFiles("*", SearchOption.AllDirectories))
                ProtectFile(file.FullName, log);
            foreach (var sub in di.GetDirectories("*", SearchOption.AllDirectories))
            {
                try
                {
                    var ss = sub.GetAccessControl(AccessControlSections.All);
                    ss.SetOwner(AdministratorsSid);
                    ss.SetAccessRuleProtection(true, false);
                    ClearRules(ss);
                    AddAllowed(ss, isDirectory: true);
                    sub.SetAccessControl(ss);
                }
                catch (Exception ex) { log?.Warn("设置子目录权限失败：" + ex.Message); }
            }
        }
        catch (Exception ex) { log?.Warn("设置目录权限失败：" + ex.Message); }
    }

    public static void ProtectFile(string path, Logger? log = null)
    {
        try
        {
            EnablePrivilege("SeTakeOwnershipPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            var fi = new FileInfo(path);
            if (!fi.Exists) return;
            var fs = fi.GetAccessControl(AccessControlSections.All);
            fs.SetOwner(AdministratorsSid);
            fs.SetAccessRuleProtection(true, false);
            ClearRules(fs);
            AddAllowed(fs, isDirectory: false);
            fi.SetAccessControl(fs);
        }
        catch (Exception ex) { log?.Warn("设置文件权限失败：" + ex.Message); }
    }

    private static void ClearRules(FileSystemSecurity security)
    {
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>().ToList();
        foreach (var rule in rules)
        {
            try { security.RemoveAccessRuleAll(rule); } catch { }
        }
    }

    private static void AddAllowed(FileSystemSecurity security, bool isDirectory)
    {
        var inherit = isDirectory
            ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit
            : InheritanceFlags.None;
        foreach (var sid in new[] { SystemSid, AdministratorsSid })
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
    }

    /// <summary>提权后启用设置所有者所需的令牌特权；失败不抛异常，由上层 ACL 调用自行按权限处理。</summary>
    private static void EnablePrivilege(string name)
    {
        IntPtr token = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x00000020 | 0x00000008, out token)) return; // TOKEN_ADJUST_PRIVILEGES|TOKEN_QUERY
            var luid = new LUID();
            if (!LookupPrivilegeValueW(null, name, out luid)) return;
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = 0x00000002 }; // SE_PRIVILEGE_ENABLED
            AdjustTokenPrivileges(token, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch { }
        finally { if (token != IntPtr.Zero) CloseHandle(token); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID Luid;
        public uint Attributes;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState, uint bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
