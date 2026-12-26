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

    // 托盘与桌面状态卡片共用同一份安装/服务状态缓存，保证两者「就绪」判定完全一致，
    // 同时避免每 500ms 状态刷新反复调用 schtasks / 注册表查询。
    private static readonly object StateCacheLock = new();
    private static InstallState? _stateCache;

    /// <summary>
    /// 安装状态缓存读取：非 force 时永不执行 schtasks 子进程，直接返回最近一次后台刷新结果，
    /// 保证 500ms 托盘 / 界面状态同步绝不卡顿；后台每 30 秒或组件变更后以 force=true 刷新。
    /// </summary>
    public static InstallState GetInstallStateCached(bool force = false)
    {
        if (!force)
        {
            lock (StateCacheLock)
                if (_stateCache != null) return _stateCache;
        }
        var state = GetInstallState();
        lock (StateCacheLock) _stateCache = state;
        return state;
    }

    public static void InvalidateInstallStateCache()
    {
        lock (StateCacheLock) _stateCache = null;
    }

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
            App.Log.Technical("RunElevated failed: " + ex.Message);
            throw new InvalidOperationException(L.Fmt("inst_err_elevate_detail", ex.Message));
        }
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
        if (!IsAdmin()) return (false, L.Get("inst_err_elevate"));
        if (!IsCpDllBuilt)
            return (false, L.Get("inst_err_cp_missing"));

        Directory.CreateDirectory(AppConfig.InstallDir);
        var target = AppConfig.CpDllPath;
        var source = Path.Combine(AppContext.BaseDirectory, "BtUnlockCp.dll");
        if (!string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
            File.Copy(source, target, true);

        var reg = RunCmd("reg", $"add \"HKCR\\CLSID\\{CpClsid}\\InprocServer32\" /ve /t REG_SZ /d \"{target}\" /f", 8000);
        if (reg.ExitCode != 0) { App.Log.Technical("CP CLSID reg failed: " + reg.Error); return (false, L.Get("inst_err_cp_reg")); }
        RunCmd("reg", $"add \"HKCR\\CLSID\\{CpClsid}\\InprocServer32\" /v ThreadingModel /t REG_SZ /d Apartment /f", 8000);
        RunCmd("reg", $"add \"HKCR\\CLSID\\{CpClsid}\" /ve /t REG_SZ /d \"BtUnlock Credential Provider\" /f", 8000);
        var cp = RunCmd("reg",
            $@"add ""HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{CpClsid}"" /ve /t REG_SZ /d ""BtUnlock"" /f", 8000);
        if (cp.ExitCode != 0) { App.Log.Technical("CP provider reg failed: " + cp.Error); return (false, L.Get("inst_err_cp_reg")); }

        InvalidateInstallStateCache();
        return (true, L.Get("inst_ok_cp_installed"));
    }

    public static (bool Ok, string Message) UninstallCredentialProvider()
    {
        if (!IsAdmin()) return (false, L.Get("inst_err_elevate"));
        RunCmd("reg", $"delete \"HKCR\\CLSID\\{CpClsid}\" /f", 8000);
        RunCmd("reg",
            $@"delete ""HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\Credential Providers\{CpClsid}"" /f", 8000);
        try { if (File.Exists(AppConfig.CpDllPath)) File.Delete(AppConfig.CpDllPath); } catch { }
        InvalidateInstallStateCache();
        return (true, L.Get("inst_ok_cp_removed"));
    }

    /// <summary>重启蓝牙 PAN 网卡以恢复手机蓝牙网络共享链路（需管理员）。</summary>
    public static (bool Ok, string Message) ResetPanAdapter()
    {
        if (!IsAdmin()) return (false, L.Get("inst_err_elevate"));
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
        if (string.IsNullOrEmpty(name)) return (false, L.Get("inst_err_pan_missing"));
        RunCmd("netsh", $"interface set interface name=\"{name}\" admin=disabled", 10000);
        Thread.Sleep(1500);
        var r = RunCmd("netsh", $"interface set interface name=\"{name}\" admin=enabled", 10000);
        if (r.ExitCode != 0) App.Log.Technical("ResetPanAdapter failed: " + r.Error);
        return r.ExitCode == 0 ? (true, L.Fmt("inst_ok_pan", name)) : (false, L.Get("inst_err_pan"));
    }

    public static (bool Ok, string Message) FullInstall()
    {
        if (!IsAdmin()) return (false, L.Get("inst_err_admin_install"));
        Directory.CreateDirectory(AppConfig.DataDir);
        if (!SecureAcl.ProtectDirectory(AppConfig.DataDir))
        {
            App.Log.Technical("SecureAcl.ProtectDirectory failed for " + AppConfig.DataDir);
            return (false, L.Get("inst_err_data_acl"));
        }
        var messages = new List<string>();
        // 升级/修复安装一律删除旧 cred.bin（不读取其内容），要求重新输入登录密码
        bool hadCred = CredentialService.HasCredential;
        CredentialService.Delete();
        if (hadCred) messages.Add("✔ " + L.Get("inst_msg_pwd_cleared"));
        var (b, mb) = EnsureBootMonitor();
        messages.Add((b ? "✔ " : "✘ ") + mb);
        if (IsCpDllBuilt)
        {
            var (c, mc) = InstallCredentialProvider();
            messages.Add((c ? "✔ " : "✘ ") + (c ? L.Get("inst_msg_cp_installed") : mc));
        }
        else messages.Add("✘ " + L.Get("inst_msg_cp_missing"));
        var h = LockScreenHintService.Restore();
        if (!h.Ok) messages.Add("⚠ " + h.Message);
        InvalidateInstallStateCache();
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
        if (!IsAdmin()) return (false, L.Get("inst_err_elevate"));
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
            if (r.ExitCode != 0) { App.Log.Technical("schtasks create failed: " + r.Error); return (false, L.Get("inst_err_bg")); }
            RunCmd("schtasks", $"/Run /TN \"{BootTaskName}\"", 8000);
            InvalidateInstallStateCache();
            return (true, L.Get("inst_ok_bg"));
        }
        catch (Exception ex) { App.Log.Technical("EnsureBootMonitor failed: " + ex.Message); return (false, L.Get("inst_err_bg")); }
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
        InvalidateInstallStateCache();
        return (true, L.Get("inst_ok_bg_stopped"));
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
        if (!IsAdmin()) return (false, L.Get("inst_err_admin_uninstall"));
        var messages = new List<string>();
        messages.Add((DisableBootMonitor().Ok ? "✔ " : "✘ ") + L.Get("inst_msg_bg_stopped"));
        messages.Add((UninstallCredentialProvider().Ok ? "✔ " : "✘ ") + L.Get("inst_msg_cp_removed"));
        var h = LockScreenHintService.Restore();
        messages.Add((h.Ok ? "✔ " : "⚠ ") + h.Message);
        CredentialService.Delete();
        PresenceStore.Clear();
        messages.Add("✔ " + L.Get("inst_msg_pwd_deleted"));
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
                messages.Add("✔ " + L.Get("inst_msg_data_deleted"));
            }
            catch (Exception ex) { App.Log.Technical("Data cleanup failed: " + ex.Message); messages.Add("⚠ " + L.Get("inst_msg_data_clean_failed")); }
        }
        else if (File.Exists(AppConfig.ConfigPath))
        {
            messages.Add("✔ " + L.Get("inst_msg_data_kept"));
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
            messages.Add("✔ " + L.Get("inst_msg_shortcuts_deleted"));
        }
        catch (Exception ex) { App.Log.Technical("Registry/shortcut cleanup failed: " + ex.Message); messages.Add("⚠ " + L.Get("inst_msg_shortcuts_failed")); }

        var uninstaller = Path.Combine(AppConfig.InstallDir, "uninstall.exe");
        if (!File.Exists(uninstaller)) RemoveProgramFiles();
        InvalidateInstallStateCache();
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
            using var p = Process.Start(psi) ?? throw new Exception(L.Get("inst_err_run_cmd"));
            // 异步排空标准输出/错误，避免管道填满导致子进程阻塞、WaitForExit 超时失效
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(entireProcessTree: true); } catch { }
                try { p.WaitForExit(1000); } catch { }
                return (-1, outTask.IsCompleted ? outTask.Result : "", L.Get("inst_err_cmd_timeout"));
            }
            try { Task.WaitAll(new Task[] { outTask, errTask }, 2000); } catch { }
            return (p.ExitCode, outTask.IsCompleted ? outTask.Result : "", errTask.IsCompleted ? errTask.Result : "");
        }
        catch (Exception ex) { return (-1, "", ex.Message); }
    }
}
