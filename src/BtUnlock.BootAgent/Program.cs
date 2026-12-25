using BtUnlock.Models;
using BtUnlock.Services;

namespace BtUnlock;

/// <summary>
/// 常驻后台监控（计划任务：开机启动，SYSTEM 身份运行，无需客户端）。
/// 始终监测手机蓝牙并持续写入加密的在场状态，供凭据提供程序在登录界面/锁屏界面自动解锁；
/// 与桌面客户端是否运行无关。客户端只提供界面与配置，不参与解锁判定。
/// </summary>
internal static class Program
{
    private static readonly string BootLog = Path.Combine(AppConfig.DataDir, "btunlock-agent.log");

    private static int Main(string[] args)
    {
        // 桌面气泡子进程：运行在用户交互会话中，必须与常驻 SYSTEM 监控实例并行，故放在全局互斥之前
        int notifyIdx = Array.FindIndex(args, a =>
            a.Equals("--notify-departure", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("--notify-recovered", StringComparison.OrdinalIgnoreCase));
        if (notifyIdx >= 0)
            return DepartureNotifier.ShowBalloon(
                notifyIdx + 1 < args.Length ? args[notifyIdx + 1] : "zh",
                args[notifyIdx].Equals("--notify-recovered", StringComparison.OrdinalIgnoreCase));

        bool force = args.Any(a => a.Equals("--force", StringComparison.OrdinalIgnoreCase));
        string mutexName = force ? @"Global\BtUnlockBootAgentTest" : @"Global\BtUnlockBootAgent";

        using var mutex = new Mutex(true, mutexName, out bool createdNew);
        if (!createdNew)
            return 0; // 已有实例在运行

        var log = new Logger(BootLog);
        // SYSTEM 身份收紧数据目录权限：仅 SYSTEM / Administrators，禁用继承并清除旧 ACL
        if (!SecureAcl.ProtectDirectory(AppConfig.DataDir, log))
            log.Warn("数据目录权限未能完全收紧，请检查目录 ACL");
        L.SetLanguage(AppConfig.Load().Language);
        log.Info("自动解锁后台服务已启动");

        BluetoothMonitor? monitor = null;

        while (true)
        {
            try
            {
                if (monitor == null)
                {
                    log.Info("正在检测授权手机…");
                    monitor = new BluetoothMonitor(AppConfig.Load(), log, isAuthority: true);
                    monitor.Start();
                }
                else if (ShouldReloadConfig())
                {
                    // 配置（授权设备/开关）被客户端修改后立即生效
                    log.Info("设置已更新，已重新加载");
                    monitor.Dispose();
                    monitor = new BluetoothMonitor(AppConfig.Load(), log, isAuthority: true);
                    monitor.Start();
                }
            }
            catch (Exception ex)
            {
                log.Error("后台监控循环异常：" + ex.Message);
            }
            Thread.Sleep(1000);
        }
    }

    private static string _lastCfgSig = "";

    /// <summary>只在实际设置变化时重建监控；识别耗时统计写入不触发重建，避免打断解锁检测。</summary>
    private static bool ShouldReloadConfig()
    {
        try
        {
            var sig = AppConfig.SettingsSignature();
            if (sig == "") return false;
            if (_lastCfgSig == "") { _lastCfgSig = sig; return false; }
            if (sig != _lastCfgSig)
            {
                _lastCfgSig = sig;
                return true;
            }
        }
        catch { }
        return false;
    }
}
