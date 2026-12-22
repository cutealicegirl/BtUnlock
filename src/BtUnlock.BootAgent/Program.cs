using System.Diagnostics;
using System.Security.Principal;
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
    private const string BootLog = @"C:\Users\Public\btunlock-boot.log";

    private static int Main(string[] args)
    {
        bool force = args.Any(a => a.Equals("--force", StringComparison.OrdinalIgnoreCase));
        string mutexName = force ? @"Global\BtUnlockBootAgentTest" : @"Global\BtUnlockBootAgent";

        using var mutex = new Mutex(true, mutexName, out bool createdNew);
        if (!createdNew)
            return 0; // 已有实例在运行

        var log = new Logger(BootLog);
        try
        {
            string who = WindowsIdentity.GetCurrent().Name;
            log.Info($"后台蓝牙监控启动（pid={Environment.ProcessId}，身份={who}，force={force}）");
        }
        catch { }

        BluetoothMonitor? monitor = null;

        while (true)
        {
            try
            {
                if (monitor == null)
                {
                    log.Info("启动蓝牙监控（后台常驻，无需客户端）");
                    monitor = new BluetoothMonitor(AppConfig.Load(), log);
                    monitor.Start();
                }
                else if (ShouldReloadConfig())
                {
                    // 配置（授权设备/开关）被客户端修改后热重载，无需等待重启
                    log.Info("检测到配置变更，重新加载蓝牙监控");
                    monitor.Dispose();
                    monitor = new BluetoothMonitor(AppConfig.Load(), log);
                    monitor.Start();
                }
            }
            catch (Exception ex)
            {
                log.Error("后台监控循环异常：" + ex.Message);
            }
            Thread.Sleep(2000);
        }
    }

    private static DateTime _lastCfgWrite = DateTime.MinValue;

    private static bool ShouldReloadConfig()
    {
        try
        {
            var writeTime = File.GetLastWriteTimeUtc(AppConfig.ConfigPath);
            if (_lastCfgWrite == DateTime.MinValue) { _lastCfgWrite = writeTime; return false; }
            if (writeTime > _lastCfgWrite)
            {
                _lastCfgWrite = writeTime;
                return true;
            }
        }
        catch { }
        return false;
    }
}
