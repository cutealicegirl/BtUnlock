using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>
/// 仅允许 SYSTEM 与 Administrators 访问 %ProgramData%\BtUnlock。
/// 禁用继承（不保留继承规则）并清除所有既有的 Allow/Deny 规则，
/// 确保历史版本授予登录用户、Users 或其他账户的权限不会残留。
/// 本软件仅限个人电脑，客户端带 requireAdministrator 清单，因此管理员与 SYSTEM 均可读写受保护数据。
/// 所有收紧方法返回是否成功；调用方在保存密码等关键写入前必须检查返回值。
/// </summary>
public static class SecureAcl
{
    private static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier AdministratorsSid = new(WellKnownSidType.BuiltinAdministratorsSid, null);

    /// <summary>收紧数据目录、子目录与全部文件 ACL；任一环节失败即返回 false。</summary>
    public static bool ProtectDirectory(string path, Logger? log = null)
    {
        bool ok = true;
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
                if (!ProtectFile(file.FullName, log)) ok = false;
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
                catch (Exception ex) { ok = false; log?.Warn("设置子目录权限失败：" + ex.Message); }
            }
            if (!IsProtected(di.FullName)) ok = false;
        }
        catch (Exception ex) { ok = false; log?.Warn("设置目录权限失败：" + ex.Message); }
        return ok;
    }

    public static bool ProtectFile(string path, Logger? log = null)
    {
        bool ok = false;
        try
        {
            EnablePrivilege("SeTakeOwnershipPrivilege");
            EnablePrivilege("SeRestorePrivilege");
            var fi = new FileInfo(path);
            if (!fi.Exists) return true;
            var fs = fi.GetAccessControl(AccessControlSections.All);
            fs.SetOwner(AdministratorsSid);
            fs.SetAccessRuleProtection(true, false);
            ClearRules(fs);
            AddAllowed(fs, isDirectory: false);
            fi.SetAccessControl(fs);
            ok = IsProtected(fi.FullName);
        }
        catch (Exception ex) { log?.Warn("设置文件权限失败：" + ex.Message); }
        // presence.bin / state.json 是后台代理高频原子替换的可重建状态缓存，
        // 被占用或处于删除挂起时可能出现「句柄无效」；宁可删除过期缓存由代理重建，
        // 也不能因单个瞬态文件阻断安装或密码保存。目录 ACL 已禁用继承且仅授权 SYSTEM/Administrators，
        // 新建文件自动继承同一权限，锁屏组件另有 10 秒时效校验（fail-closed）。
        if (!ok && IsTransientStateFile(path) && TryRemoveTransient(path))
        {
            log?.Warn("已删除无法收紧权限的瞬态状态文件：" + Path.GetFileName(path));
            return true;
        }
        return ok;
    }

    private static bool IsTransientStateFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.Equals("presence.bin", StringComparison.OrdinalIgnoreCase)
            || name.Equals("presence.bin.tmp", StringComparison.OrdinalIgnoreCase)
            || name.Equals("state.json", StringComparison.OrdinalIgnoreCase)
            || name.Equals("state.json.tmp", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryRemoveTransient(string path)
    {
        for (int i = 0; i < 3; i++)
        {
            try
            {
                if (!File.Exists(path)) return true;
                File.Delete(path);
                if (!File.Exists(path)) return true;
            }
            catch { }
            Thread.Sleep(100);
        }
        try { return !File.Exists(path); } catch { return false; }
    }

    /// <summary>写入密码前的最终闸门：先重新收紧目录与密码文件，再回读核验实际 ACL。</summary>
    public static bool EnsureDataDirectoryLockedDown(Logger? log = null)
    {
        bool ok = ProtectDirectory(AppConfig.DataDir, log);
        if (!IsProtected(AppConfig.DataDir)) ok = false;
        if (File.Exists(AppConfig.CredentialPath) && !IsProtected(AppConfig.CredentialPath)) ok = false;
        if (!ok) log?.Warn("数据目录权限核验未通过，已拒绝写入登录密码");
        return ok;
    }

    /// <summary>回读核验：所有者 Administrators、禁用继承且仅 SYSTEM 与 Administrators 拥有完全控制。</summary>
    public static bool IsProtected(string path)
    {
        try
        {
            var di = new DirectoryInfo(path);
            if (di.Exists) return Verify(di.GetAccessControl(AccessControlSections.All), isDirectory: true);
            var fi = new FileInfo(path);
            if (!fi.Exists) return true;
            return Verify(fi.GetAccessControl(AccessControlSections.All), isDirectory: false);
        }
        catch { return false; }
    }

    private static bool Verify(FileSystemSecurity security, bool isDirectory)
    {
        if (!security.AreAccessRulesProtected) return false;
        if (!Equals(security.GetOwner(typeof(SecurityIdentifier)), AdministratorsSid)) return false;
        var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier))
            .OfType<FileSystemAccessRule>().ToList();
        if (rules.Any(r => r.AccessControlType == AccessControlType.Deny)) return false;
        var allowed = rules.Select(r => r.IdentityReference).OfType<SecurityIdentifier>().ToHashSet();
        if (allowed.Count != 2 || !allowed.Contains(SystemSid) || !allowed.Contains(AdministratorsSid)) return false;
        foreach (var r in rules)
        {
            if ((r.FileSystemRights & FileSystemRights.FullControl) != FileSystemRights.FullControl) return false;
            if (isDirectory && (r.InheritanceFlags & (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) !=
                               (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) return false;
        }
        return true;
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
