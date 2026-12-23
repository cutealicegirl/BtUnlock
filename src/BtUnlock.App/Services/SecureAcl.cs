using System.Security.AccessControl;
using System.Security.Principal;

namespace BtUnlock.Services;

public static class SecureAcl
{
    /// <summary>当前交互用户的 SID（用于在收紧目录权限时保留其读写能力，避免普通权限启动后无法读配置/写状态）。</summary>
    private static SecurityIdentifier? CurrentUserSid()
    {
        try { return WindowsIdentity.GetCurrent().User; }
        catch { return null; }
    }

    public static void ProtectFile(string path, Logger? log = null)
    {
        try
        {
            var si = new FileSecurity();
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var user = CurrentUserSid();
            si.SetOwner(system);
            si.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, AccessControlType.Allow));
            si.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, AccessControlType.Allow));
            if (user != null)
                si.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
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
            var ds = di.GetAccessControl();
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var user = CurrentUserSid();
            ds.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            ds.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            if (user != null)
                ds.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(ds);
        }
        catch (Exception ex) { log?.Warn("设置目录权限失败：" + ex.Message); }
    }

    /// <summary>仅把当前用户的读写权限补回数据目录（不改变其他 ACL），用于修复历史版本收紧权限后普通权限客户端无法读写的问题。</summary>
    public static void EnsureCurrentUserAccess(string path, Logger? log = null)
    {
        try
        {
            var user = CurrentUserSid();
            if (user == null) return;
            if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                var fs = fi.GetAccessControl();
                fs.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
                fi.SetAccessControl(fs);
            }
            else if (Directory.Exists(path))
            {
                var di = new DirectoryInfo(path);
                var ds = di.GetAccessControl();
                ds.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
                    InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                di.SetAccessControl(ds);
            }
        }
        catch (Exception ex) { log?.Warn("补回当前用户访问权限失败：" + ex.Message); }
    }
}
