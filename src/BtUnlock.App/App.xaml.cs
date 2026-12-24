using System.Threading;
using System.Windows;
using BtUnlock.Models;
using BtUnlock.Services;

namespace BtUnlock;

public partial class App : System.Windows.Application
{
    /// <summary>与安装包、程序集版本保持一致的显示版本号。</summary>
    public const string Version = "5.5.5";

    // 延迟到 OnStartup 修复数据目录 ACL 后再加载，避免开机后因 SYSTEM 收紧权限
    // 读到空配置、界面显示 0 台授权设备，并在随后保存时覆盖掉真实配置
    private static AppConfig? _config;
    public static AppConfig Config => _config ??= AppConfig.Load();
    public static Logger Log { get; } = new();
    public static BluetoothMonitor Monitor { get; private set; } = null!;
    public static TrayIconService? Tray { get; private set; }

    private static Mutex? _mutex;
    private static EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 先补回桌面用户权限，再读取配置、启动监控；收紧 ACL 前也保留所有已登录用户
        Directory.CreateDirectory(AppConfig.DataDir);
        SecureAcl.EnsureCurrentUserAccess(AppConfig.DataDir, Log);
        SecureAcl.ProtectDirectory(AppConfig.DataDir, Log);
        SecureAcl.EnsureCurrentUserAccess(AppConfig.DataDir, Log);
        Monitor = new BluetoothMonitor(Config, Log);
        L.SetLanguage(Config.Language);
        Log.EntryLogged += entry => Dispatcher.BeginInvoke(() =>
        {
            Entries_Insert(entry);
        });
        // 按数据目录隔离单实例标识：正常使用同一目录仍是单实例，隔离测试不会误唤真实客户端
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(AppConfig.DataDir)))[..12];
        _mutex = new Mutex(true, "Global\\BtUnlockSingleInstance_" + key, out bool createdNew);
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "Global\\BtUnlockShowWindow_" + key);
        if (!createdNew)
        {
            // 上一进程异常退出可能留下废弃互斥体，尝试接管；若确实有活实例则仍按单实例唤起
            try { createdNew = _mutex.WaitOne(0); }
            catch (AbandonedMutexException) { createdNew = true; }
        }

        var args = e.Args.Select(a => a.ToLowerInvariant()).ToArray();
        bool silent = args.Contains("--silent");
        if (args.Contains("--restore-lock-screen"))
        {
            var r = LockScreenHintService.RestoreDefault();
            if (!silent)
                MessageBox.Show(r.Message, "BtUnlock 锁屏壁纸", MessageBoxButton.OK,
                    r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            Shutdown();
            return;
        }
        if (args.Contains("--install") || args.Contains("--elevate-install"))
        {
            var r = InstallationService.FullInstall();
            if (!silent)
                MessageBox.Show(r.Message, "BtUnlock 安装", MessageBoxButton.OK,
                    r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            Shutdown();
            return;
        }
        if (args.Contains("--uninstall") || args.Contains("--elevate-uninstall") || args.Contains("--uninstall-full"))
        {
            bool keepConfig = args.Contains("--keep-config");
            var r = InstallationService.FullUninstall(keepConfig);
            if (args.Contains("--uninstall-full"))
                InstallationService.RunNsUninstaller();
            if (!silent)
                MessageBox.Show(r.Message, "BtUnlock 卸载", MessageBoxButton.OK,
                    r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            Shutdown();
            return;
        }

        if (!createdNew)
        {
            _showEvent.Set();
            Shutdown();
            return;
        }

        _ = Task.Run(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(ShowMainWindow);
        });

        Monitor.Start();
        Tray = new TrayIconService(Monitor, ShowMainWindow, () =>
        {
            Monitor.Dispose();
            Tray?.Dispose();
            Current.Shutdown();
        }, Log);

        bool autoStartMode = args.Contains("--monitor");
        if (!autoStartMode || Config.Enabled)
        {
            var window = new MainWindow();
            if (autoStartMode) window.WindowState = WindowState.Minimized;
            else window.Show();
        }
    }

    /// <summary>从托盘 / 单实例唤起窗口：先 Show 恢复隐藏状态，再还原并激活，避免任务栏无按钮、窗口不出现。</summary>
    private static void ShowMainWindow()
    {
        var win = Current.Windows.OfType<MainWindow>().FirstOrDefault();
        if (win == null) { new MainWindow().Show(); return; }
        win.Show();
        win.WindowState = WindowState.Normal;
        win.Activate();
    }

    private static void Entries_Insert(LogEntry entry)
    {
        // 界面只显示面向用户的记录；技术细节仍完整写入日志文件
        if (entry.Level == "DEBUG") return;
        var list = App.Log.Entries;
        list.Insert(0, entry);
        while (list.Count > 400) list.RemoveAt(list.Count - 1);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Monitor.Dispose();
        Tray?.Dispose();
        if (_mutex != null)
        {
            // 命令行模式（--install / --uninstall / --restore-lock-screen）在 mutex 创建前就退出
            try { _mutex.ReleaseMutex(); } catch { }
            _mutex.Dispose();
            _mutex = null;
        }
        base.OnExit(e);
    }
}
