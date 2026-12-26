using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using BtUnlock.Models;

namespace BtUnlock.Services;

public sealed class CredentialRecord
{
    public string User { get; set; } = "";   // 可为 DOMAIN\user、.\user 或 Microsoft 账户邮箱
    public string Password { get; set; } = "";
    public string Domain { get; set; } = "";
    public DateTime SavedAt { get; set; } = DateTime.Now;
}

public static class CredentialService
{
    public static bool HasCredential => File.Exists(AppConfig.CredentialPath);

    public static CredentialRecord? Load() => Dpapi.ReadProtectedJson<CredentialRecord>(AppConfig.CredentialPath);

    /// <summary>写入前强制核验数据目录 ACL，写入后核验密码文件 ACL；任一步失败即拒绝保存并清理该文件。</summary>
    public static void Save(string user, string password, string domain = "")
    {
        if (!SecureAcl.EnsureDataDirectoryLockedDown())
        {
            App.Log.Technical("SecureAcl.EnsureDataDirectoryLockedDown failed before password save");
            throw new UnauthorizedAccessException(L.Get("cred_err_dir_lock"));
        }
        var rec = new CredentialRecord { User = user.Trim(), Password = password, Domain = domain.Trim() };
        Dpapi.WriteProtectedJson(AppConfig.CredentialPath, rec);
        if (!SecureAcl.ProtectFile(AppConfig.CredentialPath))
        {
            try { File.Delete(AppConfig.CredentialPath); } catch { }
            App.Log.Technical("SecureAcl.ProtectFile failed for credential file; removed it");
            throw new UnauthorizedAccessException(L.Get("cred_err_file_lock"));
        }
    }

    public static void Delete()
    {
        if (File.Exists(AppConfig.CredentialPath)) File.Delete(AppConfig.CredentialPath);
    }

    /// <summary>使用 LogonUser 校验凭据是否可用于 Windows 登录（不对密码做网络传输）。</summary>
    public static (bool Ok, string Error) Validate(string user, string password, string domain = "")
    {
        if (string.IsNullOrWhiteSpace(user))
            return (false, L.Get("cred_err_user_empty"));
        if (string.IsNullOrEmpty(password))
            return (false, L.Get("cred_err_pwd_empty"));

        var candidates = new List<(string Domain, string User)>();
        if (!string.IsNullOrWhiteSpace(domain))
        {
            candidates.Add((domain.Trim(), user.Trim()));
        }
        var trimmed = user.Trim();
        var slash = trimmed.IndexOf('\\');
        if (slash > 0)
            candidates.Add((trimmed[..slash], trimmed[(slash + 1)..]));
        else
        {
            candidates.Add((".", trimmed));
            candidates.Add((Environment.MachineName, trimmed));
            candidates.Add(("", trimmed));
        }
        // Microsoft 账户可能以 MicrosoftAccount\email 形式登录
        if (!trimmed.Contains('\\') && trimmed.Contains('@'))
            candidates.Add(("MicrosoftAccount", trimmed));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (d, u) in candidates)
        {
            var key = d + "\\" + u;
            if (!seen.Add(key)) continue;
            var ok = LogonUser(u, d, password, LOGON32_LOGON_UNLOCK, LOGON32_PROVIDER_DEFAULT, out var token);
            if (ok)
            {
                CloseHandle(token);
                return (true, L.Fmt("cred_validate_ok", d + "\\" + u));
            }
        }
        return (false, L.Get("cred_err_validate"));
    }

    private const int LOGON32_LOGON_UNLOCK = 7;
    private const int LOGON32_PROVIDER_DEFAULT = 0;

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LogonUser(
        string lpszUsername, string? lpszDomain, string lpszPassword,
        int dwLogonType, int dwLogonProvider, out IntPtr phToken);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
