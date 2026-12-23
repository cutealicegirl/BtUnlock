using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using BtUnlock.Models;

namespace BtUnlock.Services;

public static class InstallationService
{
    public const string TaskName = "BtUnlockAutoStart";
    public const string BootTaskName = "BtUnlockBootMonitor";
    public const string CpClsid = "{7E6F3A41-9C2B-4D8E-B1A5-2F0C8D4E7A19}";

    public static bool IsAdmin()
    {
        using var id = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "BtUnlock.exe");

    public static void RunElevated(string arguments, bool wait = false)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ExePath,
            Arguments = arguments,
            UseShellExecute = true,
            Verb = "runas"
        };
        try
        {
            var p = Process.Start(psi);
            if (wait && p != null) p.WaitForExit();
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("需要管理员权限：" + ex.Message);
        }
    }

    public static bool IsAutoStartEnabled()
    {
        try
        {
            var r = RunCmd("schtasks", $"/Query /TN \"{TaskName}\" /FO LIST", 5000);
            return r.ExitCode == 0 && r.Output.Contains(TaskName);
        }
        catch { }
        return false;
    }

    public static (bool Ok, string Message) EnableAutoStart()
    {
        var exe = ExePath.Replace("\"", "\\\"");
        var r = RunCmd("schtasks",
            $"/Create /TN \"{TaskName}\" /TR \"\\\"{exe}\\\" --monitor\" /SC ONLOGON /RL HIGHEST /F", 10000);
        // 兼容回退：任务计划失败时写 Run 键
        if (r.ExitCode != 0)
        {
            try
            {
                using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Run", true);
                key?.SetValue("BtUnlock", $"\"{ExePath}\" --monitor");
                return (true, "已通过注册表 Run 键设置开机自启（非管理员模式，部分系统级操作需手动提权）");
            }
            catch (Exception ex) { return (false, "创建自启动失败：" + ex.Message); }
        }
        return (true, "已创建登录自启动计划任务（最高权限）");
    }

    public static (bool Ok, string Message) DisableAutoStart()
    {
        var r = RunCmd("schtasks", $"/Delete /TN \"{TaskName}\" /F", 8000);
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", true);
            key?.DeleteValue("BtUnlock", false);
        }
        catch { }
        return (true, r.ExitCode == 0 ? "已移除自启动" : "已移除自启动项");
    }

    public static bool IsCpDllBuilt => File.Exists(AppConfig.CpDllPath) ||
        File.Exists(Path.Combine(AppContext.BaseDirectory, "BtUnlockCp.dll"));

    public static bool IsCpRegistered()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(
                $@"CLSID\{CpClsid}\InprocServer32");
            var path = k?.GetValue("") as string;
            return !string.IsNullOrEmpty(path) && path.Equals(AppConfig.CpDllPath, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static (bool Ok, string Message) InstallCredentialProvider()
    {
        if (!IsAdmin()) return (false, "需要管理员权限，请点击「以管理员身份安装」");
        if (!IsCpDllBuilt)
            return (false, "尚未编译 BtUnlockCp.dll：请安装 Visual Studio Build Tools(C++ 桌面开发 + Windows SDK) 后运行 scripts\\build-cp.cmd");

        Directory.CreateDirectory(AppConfig.InstallDir);
        var target = AppConfig.CpDllPath;
        var source = Path.Combine(AppContext.BaseDirectory, "BtUnlockCp.dll");
        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            File.Copy(source, target, true);

        var reg = RunCmd("reg", $"add \"HKCR\\CLSID\\{CpClsid}\\InprocServer32\" /ve /t REG_SZ /d \"{target}\" /f", 8000);
        if (reg.ExitCode != 0) return (false, "注册 COM 组件失败：" + reg.Error);
        RunCmd("reg", $"add \"HKCR\\CLSID\\{CpClsid}\\InprocServer32\" /v ThreadingModel /t REG_SZ /d Apartment /f", 8000);
        RunCmd("reg", $"add \"HKCR\\CLSID\\{CpClsid}\" /ve /t REG_SZ /d \"BtUnlock Credential Provider\" /f", 8000);
        var cp = RunCmd("reg",
            $@"add ""HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{CpClsid}"" /ve /t REG_SZ /d ""BtUnlock"" /f", 8000);
        if (cp.ExitCode != 0) return (false, "注册凭据提供程序失败：" + cp.Error);

        return (true, "凭据提供程序已安装并注册，下次锁屏生效");
    }

    public static (bool Ok, string Message) UninstallCredentialProvider()
    {
        if (!IsAdmin()) return (false, "需要管理员权限");
        RunCmd("reg", $"delete \"HKCR\\CLSID\\{CpClsid}\" /f", 8000);
        RunCmd("reg",
            $@"delete ""HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{CpClsid}"" /f", 8000);
        try { if (File.Exists(AppConfig.CpDllPath)) File.Delete(AppConfig.CpDllPath); } catch { }
        return (true, "凭据提供程序已卸载，下次锁屏生效");
    }

    /// <summary>重启蓝牙 PAN 网卡以恢复手机蓝牙网络共享链路（需管理员）。</summary>
    public static (bool Ok, string Message) ResetPanAdapter()
    {
        if (!IsAdmin()) return (false, "需要管理员权限");
        var list = RunCmd("netsh", "interface show interface", 8000);
        string? name = null;
        foreach (var line in list.Output.Split('\n'))
        {
            if (line.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("蓝牙", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split(new[] { "  " }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 3) { name = parts[2].Trim(); break; }
            }
        }
        if (string.IsNullOrEmpty(name)) return (false, "未找到蓝牙 PAN 网络适配器，请确认手机已开启「蓝牙网络共享」并在 Windows 中连接过接入点");
        RunCmd("netsh", $"interface set interface name=\"{name}\" admin=disabled", 10000);
        Thread.Sleep(1500);
        var r = RunCmd("netsh", $"interface set interface name=\"{name}\" admin=enabled", 10000);
        return r.ExitCode == 0 ? (true, $"已重置蓝牙 PAN 适配器：{name}") : (false, "重置失败：" + r.Error);
    }

    public static (bool Ok, string Message) FullInstall()
    {
        if (!IsAdmin()) return (false, "请以管理员身份运行安装");
        Directory.CreateDirectory(AppConfig.DataDir);
        SecureAcl.ProtectDirectory(AppConfig.DataDir);
        var messages = new List<string>();
        // 自动解锁由开机后台监控（BtUnlockBootMonitor / BtUnlockAgent.exe）承担，客户端不再开机自启
        DisableAutoStart();
        messages.Add("✔ 已取消客户端开机自启（自动解锁由后台监控完成，无需客户端运行）");
        if (IsCpDllBuilt)
        {
            var (c, mc) = InstallCredentialProvider(); messages.Add((c ? "✔ " : "✘ ") + mc);
        }
        else messages.Add("⚠ 凭据提供程序 DLL 未编译，自动解锁暂不可用；请先运行 scripts\\build-cp.cmd");
        var h = LockScreenHintService.Restore();
        messages.Add((h.Ok ? "✔ " : "⚠ ") + "锁屏壁纸：不叠加提示背景，保持/恢复系统默认（" + h.Message + "）");
        return (true, string.Join("\n", messages));
    }

    public static (bool Ok, string Message) DisableBootMonitor()
    {
        RunCmd("schtasks", $"/End /TN \"{BootTaskName}\"", 8000);
        RunCmd("schtasks", $"/Delete /TN \"{BootTaskName}\" /F", 8000);
        try
        {
            foreach (var p in Process.GetProcessesByName("BtUnlockAgent"))
            {
                try { p.Kill(); } catch { }
            }
        }
        catch { }
        return (true, "已停止并移除开机后台监控");
    }

    public static (bool Ok, string Message) FullUninstall(bool keepAuthorizedDevices = false)
    {
        if (!IsAdmin()) return (false, "请以管理员身份运行卸载");
        var messages = new List<string>();
        messages.Add((DisableAutoStart().Ok ? "✔ " : "✘ ") + "已移除开机自启");
        messages.Add((DisableBootMonitor().Ok ? "✔ " : "✘ ") + "已停止并移除后台监控");
        messages.Add((UninstallCredentialProvider().Ok ? "✔ " : "✘ ") + "已卸载凭据提供程序");
        var h = LockScreenHintService.Restore();
        messages.Add((h.Ok ? "✔ " : "⚠ ") + h.Message);
        CredentialService.Delete();
        PresenceStore.Clear();
        messages.Add("✔ 已清除加密凭据与实时在场状态");
        if (!keepAuthorizedDevices && File.Exists(AppConfig.ConfigPath))
        {
            File.Delete(AppConfig.ConfigPath);
            messages.Add("✔ 已清除授权设备与配置");
        }
        return (true, string.Join("\n", messages));
    }

    public static (int ExitCode, string Output, string Error) RunCmd(string file, string args, int timeoutMs = 8000)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var p = Process.Start(psi) ?? throw new Exception("无法启动进程");
            var o = p.StandardOutput.ReadToEnd();
            var e = p.StandardError.ReadToEnd();
            if (!p.WaitForExit(timeoutMs)) p.Kill();
            return (p.ExitCode, o, e);
        }
        catch (Exception ex) { return (-1, "", ex.Message); }
    }
}
