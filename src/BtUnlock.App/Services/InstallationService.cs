using System.Diagnostics;
using System.Security.Principal;
using System.Text;
using BtUnlock.Models;

namespace BtUnlock.Services;

public sealed record InstallState(
    bool Installed,
    string Version,
    bool FilesComplete,
    bool CpRegistered,
    bool BackgroundActive,
    bool DataPresent)
{
    /// <summary>已安装且组件、服务齐全。</summary>
    public bool Healthy => Installed && FilesComplete && CpRegistered && BackgroundActive;
    /// <summary>已安装但组件缺失或服务未启用，需要修复。</summary>
    public bool Incomplete => Installed && !Healthy;
}

public static class InstallationService
{
    public const string TaskName = "BtUnlockAutoStart";
    public const string BootTaskName = "BtUnlockBootMonitor";
    public const string CpClsid = "{7E6F3A41-9C2B-4D8E-B1A5-2F0C8D4E7A19}";

    private const string BootMonitorXml = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>BtUnlock 后台蓝牙监控：开机即运行，无需客户端</Description>
          </RegistrationInfo>
          <Triggers>
            <BootTrigger><Enabled>true</Enabled><Delay>PT8S</Delay></BootTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author"><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>true</StartWhenAvailable>
            <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
            <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <RunOnlyIfIdle>false</RunOnlyIfIdle>
            <WakeToRun>false</WakeToRun>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>7</Priority>
            <RestartOnFailure><Interval>PT1M</Interval><Count>3</Count></RestartOnFailure>
          </Settings>
          <Actions Context="Author">
            <Exec><Command>C:\Program Files\BtUnlock\BtUnlockAgent.exe</Command></Exec>
          </Actions>
        </Task>
        """;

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

    private const string WindowRunName = "BluetoothLockWindow";

    /// <summary>当前用户级别的「开机启动本窗口」开关（与 SYSTEM 后台服务独立）。</summary>
    public static bool IsStartWithWindows()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run");
            var v = key?.GetValue(WindowRunName) as string;
            return !string.IsNullOrWhiteSpace(v) && v.Contains("BtUnlock.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static (bool Ok, string Message) SetStartWithWindows(bool enable)
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) return (false, "无法打开启动项");
            if (enable) key.SetValue(WindowRunName, $"\"{ExePath}\"");
            else key.DeleteValue(WindowRunName, false);
            return (true, "");
        }
        catch (Exception ex) { return (false, ex.Message); }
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
            return (false, "解锁组件文件缺失，请重新运行 BtUnlock 安装包修复安装");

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

        return (true, "锁屏解锁组件已安装，下次锁屏生效");
    }

    public static (bool Ok, string Message) UninstallCredentialProvider()
    {
        if (!IsAdmin()) return (false, "需要管理员权限");
        RunCmd("reg", $"delete \"HKCR\\CLSID\\{CpClsid}\" /f", 8000);
        RunCmd("reg",
            $@"delete ""HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{CpClsid}"" /f", 8000);
        try { if (File.Exists(AppConfig.CpDllPath)) File.Delete(AppConfig.CpDllPath); } catch { }
        return (true, "锁屏解锁组件已移除，下次锁屏生效");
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
        // 自动解锁由开机后台服务承担，本设置窗口不需要开机自启
        DisableAutoStart();
        var (b, mb) = EnsureBootMonitor();
        messages.Add((b ? "✔ " : "✘ ") + mb);
        if (IsCpDllBuilt)
        {
            var (c, mc) = InstallCredentialProvider();
            messages.Add((c ? "✔ " : "✘ ") + (c ? "锁屏解锁组件已安装" : mc));
        }
        else messages.Add("✘ 解锁组件缺失，自动解锁暂不可用");
        var h = LockScreenHintService.Restore();
        if (!h.Ok) messages.Add("⚠ " + h.Message);
        return (true, string.Join("\n", messages));
    }

    /// <summary>后台自动解锁服务是否已启用且正在运行（不依赖当前客户端）。</summary>
    public static bool IsBackgroundMonitorActive()
    {
        try
        {
            var r = RunCmd("schtasks", $"/Query /TN \"{BootTaskName}\" /FO LIST", 5000);
            if (r.ExitCode == 0 && r.Output.Contains(BootTaskName)) return true;
        }
        catch { }
        try { if (Process.GetProcessesByName("BtUnlockAgent").Length > 0) return true; } catch { }
        return false;
    }

    public static (bool Ok, string Message) EnsureBootMonitor()
    {
        if (!IsAdmin()) return (false, "需要管理员权限");
        // 计划任务 XML 必须放在普通用户无法篡改的安装目录，避免用户可写的 %TEMP% 文件被替换后
        // 由提权进程导入造成本地提权（TOCTOU）
        var xmlPath = Path.Combine(AppConfig.InstallDir, "BtUnlockBootMonitor.xml");
        bool tempFallback = false;
        try
        {
            var xml = BootMonitorXml.Replace(@"C:\Program Files\BtUnlock", AppConfig.InstallDir);
            try
            {
                Directory.CreateDirectory(AppConfig.InstallDir);
                File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            }
            catch
            {
                // 安装目录不可写时退回临时目录，但使用随机文件名降低被抢先占位风险
                tempFallback = true;
                xmlPath = Path.Combine(Path.GetTempPath(), "btunlock-boot-" + Guid.NewGuid().ToString("N") + ".xml");
                File.WriteAllText(xmlPath, xml, Encoding.Unicode);
            }
            var r = RunCmd("schtasks", $"/Create /TN \"{BootTaskName}\" /XML \"{xmlPath}\" /F", 10000);
            if (r.ExitCode != 0) return (false, "设置后台服务失败：" + r.Error);
            RunCmd("schtasks", $"/Run /TN \"{BootTaskName}\"", 8000);
            return (true, "后台服务已就绪，开机自动运行");
        }
        catch (Exception ex) { return (false, "设置后台服务失败：" + ex.Message); }
        finally { if (tempFallback) { try { File.Delete(xmlPath); } catch { } } }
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
        return (true, "已停止后台服务");
    }

    /// <summary>检测当前安装状态，供安装包与客户端决定全新安装 / 修复 / 卸载重装。</summary>
    public static InstallState GetInstallState()
    {
        string version = "";
        string installDir = AppConfig.InstallDir;
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock");
            version = k?.GetValue("DisplayVersion") as string ?? "";
            var loc = k?.GetValue("InstallLocation") as string;
            if (!string.IsNullOrWhiteSpace(loc)) installDir = loc;
        }
        catch { }
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"Software\BtUnlock");
            var dir = k?.GetValue("InstallDir") as string;
            if (!string.IsNullOrWhiteSpace(dir) && string.IsNullOrEmpty(version)) installDir = dir;
        }
        catch { }

        bool installed = !string.IsNullOrEmpty(version) || File.Exists(Path.Combine(installDir, "BtUnlock.exe"));
        string[] required = { "BtUnlock.exe", "BtUnlock.dll", "BtUnlockAgent.exe", "BtUnlockCp.dll", "uninstall.exe" };
        bool filesComplete = required.All(f => File.Exists(Path.Combine(installDir, f)));
        bool cp = IsCpRegistered();
        bool bg = IsBackgroundMonitorActive();
        return new InstallState(installed, version, filesComplete, cp, bg, File.Exists(AppConfig.ConfigPath));
    }

    /// <summary>调用 NSIS 卸载器彻底删除安装目录、快捷方式与安装登记；无卸载器时逐文件清理。</summary>
    public static void RunNsUninstaller()
    {
        var exe = Path.Combine(AppConfig.InstallDir, "uninstall.exe");
        try
        {
            if (File.Exists(exe))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "/S",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                });
                return;
            }
        }
        catch { }
        RemoveProgramFiles();
    }

    private static void RemoveProgramFiles()
    {
        try
        {
            var dir = AppConfig.InstallDir;
            if (!Directory.Exists(dir)) return;
            var self = Environment.ProcessPath;
            foreach (var file in Directory.GetFiles(dir))
            {
                if (!string.IsNullOrEmpty(self) && file.Equals(self, StringComparison.OrdinalIgnoreCase)) continue;
                try { File.Delete(file); } catch { }
            }
            foreach (var sub in Directory.GetDirectories(dir))
            {
                try { Directory.Delete(sub, true); } catch { }
            }
            if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
        }
        catch { }
    }

    public static (bool Ok, string Message) FullUninstall(bool keepAuthorizedDevices = false)
    {
        if (!IsAdmin()) return (false, "请以管理员身份运行卸载");
        var messages = new List<string>();
        SetStartWithWindows(false);
        DisableAutoStart();
        messages.Add((DisableBootMonitor().Ok ? "✔ " : "✘ ") + "已停止自动解锁与离开自动锁屏");
        messages.Add((UninstallCredentialProvider().Ok ? "✔ " : "✘ ") + "已移除锁屏解锁组件");
        var h = LockScreenHintService.Restore();
        messages.Add((h.Ok ? "✔ " : "⚠ ") + h.Message);
        CredentialService.Delete();
        PresenceStore.Clear();
        messages.Add("✔ 已删除保存的 Windows 登录密码");
        if (!keepAuthorizedDevices)
        {
            try
            {
                if (Directory.Exists(AppConfig.DataDir))
                {
                    foreach (var file in Directory.GetFiles(AppConfig.DataDir))
                    {
                        try { File.Delete(file); } catch { }
                    }
                    if (!Directory.EnumerateFileSystemEntries(AppConfig.DataDir).Any())
                        Directory.Delete(AppConfig.DataDir);
                }
                messages.Add("✔ 已删除授权设备列表、设置与日志");
            }
            catch (Exception ex) { messages.Add("⚠ 数据清理未完成：" + ex.Message); }
        }
        else if (File.Exists(AppConfig.ConfigPath))
        {
            messages.Add("✔ 已保留授权设备列表，方便以后重新安装");
        }

        // 清理快捷方式、启动项与安装登记，确保彻底卸载
        try
        {
            var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "BtUnlock");
            if (Directory.Exists(programs)) Directory.Delete(programs, true);
            var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), "BtUnlock.lnk");
            if (File.Exists(desktop)) File.Delete(desktop);
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run", true);
            run?.DeleteValue("BluetoothLockWindow", false);
            run?.DeleteValue("BtUnlock", false);
            Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(
                @"Software\Microsoft\Windows\CurrentVersion\Uninstall\BtUnlock", false);
            Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(@"Software\BtUnlock", false);
            messages.Add("✔ 已清除快捷方式、启动项与安装登记");
        }
        catch (Exception ex) { messages.Add("⚠ 清理安装登记失败：" + ex.Message); }

        var uninstaller = Path.Combine(AppConfig.InstallDir, "uninstall.exe");
        if (!File.Exists(uninstaller)) RemoveProgramFiles();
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
