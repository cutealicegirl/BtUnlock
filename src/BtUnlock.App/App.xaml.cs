using System.Threading;
using System.Windows;
using BtUnlock.Models;
using BtUnlock.Services;

namespace BtUnlock;

public partial class App : System.Windows.Application
{
    /// <summary>与安装包、程序集版本保持一致的显示版本号。</summary>
    public const string Version = "6.2.2";

    // 延迟到 OnStartup 收紧数据目录 ACL 后再加载配置，避免读到旧 ACL 下的损坏状态
    private static AppConfig? _config;
    public static AppConfig Config => _config ??= AppConfig.Load();
    public static Logger Log { get; } = new();
    /// <summary>旧版配置迁移后需要提示用户重新输入 Windows 登录密码。</summary>
    public static bool CredentialResetNotice;
    public static BluetoothMonitor Monitor { get; private set; } = null!;
    public static TrayIconService? Tray { get; private set; }

    private static Mutex? _mutex;
    private static EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 数据目录只允许 SYSTEM 与 Administrators 访问，禁用继承并清除旧文件 ACL
        if (!SecureAcl.ProtectDirectory(AppConfig.DataDir, Log))
            Log.Warn("数据目录权限未能完全收紧，将拒绝保存登录密码");
        Monitor = new BluetoothMonitor(Config, Log, isAuthority: false);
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
        // 从旧版配置迁移：删除旧 cred.bin（绝不读取其内容）并提示重新输入密码
        if (AppConfig.NeedsCredentialReentry)
        {
            CredentialService.Delete();
            CredentialResetNotice = !silent;
            Log.Info("已清除旧版加密密码，请在「解锁设置」重新输入 Windows 登录密码");
        }
        if (args.Contains("--restore-lock-screen"))
        {
            var r = LockScreenHintService.RestoreDefault();
            if (!silent)
                MessageBox.Show(r.Message, "BtUnlock 锁屏壁纸", MessageBoxButton.OK,
                    r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            Shutdown();
            return;
        }
        if (args.Contains("--protect-data-dir"))
        {
            // 供安装包调用：使用与密码保存闸门相同的 ACL 引擎收紧并回读核验数据目录。
            // 不依赖 icacls /T 递归遍历（其遇到高频替换的状态文件可能报「句柄无效」）。
            var ok = SecureAcl.EnsureDataDirectoryLockedDown(Log);
            Shutdown(ok ? 0 : 1); // WPF Shutdown() 会重置 ExitCode，必须显式传入退出码
            return;
        }
        if (args.Contains("--install") || args.Contains("--elevate-install"))
        {
            var r = InstallationService.FullInstall();
            if (!silent)
                MessageBox.Show(r.Message, "BtUnlock 安装", MessageBoxButton.OK,
                    r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
            Shutdown(r.Ok ? 0 : 1);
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

        var window = new MainWindow();
        window.Show();
        if (CredentialResetNotice)
            Dispatcher.BeginInvoke(new Action(() => MessageBox.Show(
                "已从旧版升级：出于安全考虑，已删除保存的 Windows 登录密码。\r\n请在「解锁设置」中重新输入并保存密码，自动解锁才能生效。",
                "BtUnlock 安全升级", MessageBoxButton.OK, MessageBoxImage.Information)));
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
