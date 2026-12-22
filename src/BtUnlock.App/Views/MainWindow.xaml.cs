using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using BtUnlock.Models;
using BtUnlock.Services;

namespace BtUnlock.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private bool _uiReady;

    public MainWindow()
    {
        InitializeComponent();
        LogList.ItemsSource = App.Log.Entries;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshStatus();
        _timer.Start();

        App.Monitor.PresenceChanged += (_, _) => Dispatcher.BeginInvoke(RefreshStatus);
        App.Monitor.DevicesUpdated += () => Dispatcher.BeginInvoke(RefreshDevices);
        Loaded += (_, _) => { _uiReady = true; LoadConfigToUi(); RefreshAll(); };
        Closing += (_, e) =>
        {
            if (App.Config.MinimizeToTray && App.Tray != null)
            {
                e.Cancel = true;
                WindowState = WindowState.Minimized;
                Hide();
            }
        };
    }

    private void LoadConfigToUi()
    {
        var c = App.Config;
        ChkEnabled.IsChecked = c.Enabled;
        ChkAutoLock.IsChecked = c.AutoLock;
        ChkAutoUnlock.IsChecked = c.AutoUnlock;
        ChkWatchdog.IsChecked = c.PanWatchdog;
        ChkStrictPaired.IsChecked = c.StrictPairedOnly;
        ChkAutoSubmit.IsChecked = c.AutoSubmitCredential;
        ChkHintEnabled.IsChecked = c.ShowLockScreenHint;
        TxtHintTitle.Text = c.LockScreenHintText;
        TxtHintSub.Text = c.LockScreenHintSubText;
        TxtPollMs.Text = c.PollIntervalMs.ToString();
        TxtReconnectSec.Text = c.ReconnectIntervalSec.ToString();
        TxtUnlockRssi.Text = c.UnlockRssiThreshold.ToString();
        TxtGraceSec.Text = c.LockGraceSec.ToString();
        var cred = CredentialService.Load();
        if (cred != null)
        {
            TxtUser.Text = cred.User;
            TxtDomain.Text = cred.Domain;
        }
        else
        {
            // 自动预填当前 Windows 账户名，减少用户填错/漏填
            var identity = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            var slash = identity.IndexOf('\\');
            TxtUser.Text = slash >= 0 ? identity[(slash + 1)..] : identity;
        }
        CurrentAccountHint.Text = "当前登录账户：" + System.Security.Principal.WindowsIdentity.GetCurrent().Name +
                                  "（如使用 Microsoft 账户，请填写邮箱及该账户的登录密码）";
        RefreshPreview();
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int idx))
        {
            Tabs.SelectedIndex = idx;
            foreach (var n in new[] { NavOverview, NavDevices, NavSecurity, NavHint, NavInstall, NavHelp })
                n.IsDefault = ReferenceEquals(n, b);
            if (idx == 1) RefreshDevices();
            if (idx == 4) RefreshStatus();
        }
    }

    private void QuickToggle_Click(object sender, RoutedEventArgs e)
    {
        App.Config.Enabled = ChkEnabled.IsChecked == true;
        App.Config.AutoLock = ChkAutoLock.IsChecked == true;
        App.Config.AutoUnlock = ChkAutoUnlock.IsChecked == true;
        App.Config.PanWatchdog = ChkWatchdog.IsChecked == true;
        App.Config.StrictPairedOnly = ChkStrictPaired.IsChecked == true;
        App.Config.AutoSubmitCredential = ChkAutoSubmit.IsChecked == true;
        App.Config.Save();
        App.Log.Info("设置已更新");
        RefreshStatus();
    }

    private void BtnPause_Click(object sender, RoutedEventArgs e)
    {
        var next = !App.Monitor.Paused;
        App.Monitor.SetPaused(next);
        BtnPause.Content = next ? "恢复监控" : "暂停监控";
    }

    private void BtnLockNow_Click(object sender, RoutedEventArgs e)
    {
        App.Log.Info("用户手动触发锁屏");
        BluetoothMonitor.LockWorkStation();
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        App.Log.Info("手动刷新蓝牙设备列表");
        RefreshDevices();
    }

    private void BtnGoDevices_Click(object sender, RoutedEventArgs e) => Nav_Click(NavDevices, e);

    private void BtnClearLog_Click(object sender, RoutedEventArgs e) => App.Log.Clear();

    private void BtnGrant_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag?.ToString() is not string mac) return;
        GrantDevice(mac, FindDeviceName(mac));
    }

    private void BtnRevoke_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag?.ToString() is not string mac) return;
        var dev = App.Config.AuthorizedDevices.FirstOrDefault(d => d.Mac.Equals(mac, StringComparison.OrdinalIgnoreCase));
        if (dev == null) return;
        App.Config.AuthorizedDevices.Remove(dev);
        App.Config.Save();
        App.Log.Info($"已撤销设备授权：{dev.Name} ({dev.Mac})");
        RefreshAll();
    }

    private void BtnManualAdd_Click(object sender, RoutedEventArgs e)
    {
        if (!AuthorizedDevice.TryNormalize(TxtManualMac.Text, out var mac))
        {
            MessageBox.Show("请输入 12 位十六进制蓝牙 MAC 地址，例如 AA:BB:CC:DD:EE:FF", "格式错误");
            return;
        }
        GrantDevice(mac, string.IsNullOrWhiteSpace(TxtManualName.Text) ? mac : TxtManualName.Text.Trim());
        TxtManualMac.Clear();
        TxtManualName.Clear();
    }

    private void GrantDevice(string mac, string name)
    {
        if (!AuthorizedDevice.TryNormalize(mac, out var norm)) return;
        if (App.Config.AuthorizedDevices.Any(d => d.NormalizedMac == norm))
        {
            MessageBox.Show("该设备已授权", "提示");
            return;
        }
        var key = new string(norm.Where(char.IsAsciiHexDigit).ToArray());
        var paired = App.Monitor.Devices.FirstOrDefault(d => d.NormalizedMacKey() == key);
        var dev = new AuthorizedDevice
        {
            Mac = norm,
            Name = string.IsNullOrWhiteSpace(name) ? (paired?.Name ?? norm) : name,
            IsPaired = paired?.Paired ?? false,
            LastRssi = paired?.Rssi ?? -127
        };
        App.Config.AuthorizedDevices.Add(dev);
        App.Config.Save();
        App.Log.Info($"已授权解锁设备：{dev.Name} ({dev.Mac})");
        RefreshAll();
    }

    private string FindDeviceName(string mac)
    {
        var norm = new string(mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        return App.Monitor.Devices.FirstOrDefault(d => d.NormalizedMacKey() == norm)?.Name ?? norm;
    }

    private void BtnSaveCred_Click(object sender, RoutedEventArgs e)
    {
        TxtUser.BorderBrush = TxtPassword.BorderBrush = (System.Windows.Media.Brush)FindResource("Border");
        var (ok, err) = CredentialService.Validate(TxtUser.Text, TxtPassword.Password, TxtDomain.Text);
        if (!ok)
        {
            if (string.IsNullOrWhiteSpace(TxtUser.Text))
            {
                TxtUser.BorderBrush = Brushes.Red;
                TxtUser.Focus();
            }
            else if (string.IsNullOrEmpty(TxtPassword.Password))
            {
                TxtPassword.BorderBrush = Brushes.Red;
                TxtPassword.Focus();
            }
            CredStatus.Text = "✘ " + err;
            MessageBox.Show(err, "凭据验证失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        CredentialService.Save(TxtUser.Text, TxtPassword.Password, TxtDomain.Text);
        TxtPassword.Clear();
        App.Log.Info("Windows 解锁凭据已通过验证并加密保存（DPAPI 机器范围）");
        CredStatus.Text = "✔ " + err + " · 已加密保存";
    }

    private void ChkShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        TxtPassword.PasswordChar = ChkShowPassword.IsChecked == true ? '\0' : '●';
    }

    private void BtnTestCred_Click(object sender, RoutedEventArgs e)
    {
        var cred = CredentialService.Load();
        if (cred == null) { MessageBox.Show("尚未保存凭据", "提示"); return; }
        var (ok, err) = CredentialService.Validate(cred.User, cred.Password, cred.Domain);
        MessageBox.Show(ok ? "✔ " + err : "✘ " + err, "凭据测试");
    }

    private void BtnDeleteCred_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("确定清除已保存的 Windows 解锁凭据？清除后将无法自动解锁。", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        CredentialService.Delete();
        App.Log.Info("已清除加密凭据");
        RefreshStatus();
    }

    /// <summary>返回 true 表示当前进程已具备权限可以继续执行；false 表示已启动提权进程，当前调用应中止。</summary>
    private bool EnsureAdminOrElevate(string arg)
    {
        if (InstallationService.IsAdmin()) return true;
        if (MessageBox.Show("此操作需要管理员权限，是否以管理员身份继续？", "需要提权",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            InstallationService.RunElevated(arg);
            App.Log.Info("已请求管理员权限，请在提权后的窗口中继续操作");
        }
        return false;
    }

    private void BtnInstallCp_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrElevate("--elevate-install")) return;
        var r = InstallationService.InstallCredentialProvider();
        MessageBox.Show(r.Message, "凭据提供程序", MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info((r.Ok ? "✔ " : "✘ ") + r.Message);
        RefreshStatus();
    }

    private void BtnUninstallCp_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrElevate("--elevate-uninstall")) return;
        var r = InstallationService.UninstallCredentialProvider();
        MessageBox.Show(r.Message, "凭据提供程序", MessageBoxButton.OK, MessageBoxImage.Information);
        App.Log.Info(r.Message);
        RefreshStatus();
    }

    private void ChkHintEnabled_Checked(object sender, RoutedEventArgs e) { }

    private void BtnApplyHint_Click(object sender, RoutedEventArgs e)
    {
        App.Config.ShowLockScreenHint = ChkHintEnabled.IsChecked == true;
        App.Config.LockScreenHintText = TxtHintTitle.Text;
        App.Config.LockScreenHintSubText = TxtHintSub.Text;
        App.Config.Save();
        RefreshPreview();
        var r = LockScreenHintService.Apply();
        HintStatus.Text = (r.Ok ? "✔ " : "⚠ ") + r.Message;
        App.Log.Info(HintStatus.Text);
    }

    private void BtnRestoreHint_Click(object sender, RoutedEventArgs e)
    {
        var r = LockScreenHintService.Restore();
        HintStatus.Text = (r.Ok ? "✔ " : "⚠ ") + r.Message;
        App.Log.Info(HintStatus.Text);
    }

    private void BtnInstallAll_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrElevate("--install")) return;
        var r = InstallationService.FullInstall();
        MessageBox.Show(r.Message, "BtUnlock 安装结果", MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info("执行一键安装：" + r.Message.Replace("\n", " | "));
        RefreshAll();
    }

    private void BtnUninstallAll_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show("卸载将移除：开机自启、凭据提供程序、锁屏提示、加密凭据" +
            (MessageBox.Show("是否同时删除授权设备列表与配置？", "卸载选项", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes
                ? "以及授权设备配置。" : "，但保留授权设备配置。") +
            "\n\n确定继续？", "确认卸载", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;
        if (!EnsureAdminOrElevate("--uninstall")) return;
        var r = InstallationService.FullUninstall();
        MessageBox.Show(r.Message, "BtUnlock 卸载结果", MessageBoxButton.OK, MessageBoxImage.Information);
        App.Log.Info("执行卸载：" + r.Message.Replace("\n", " | "));
        RefreshAll();
    }

    private void BtnToggleAutoStart_Click(object sender, RoutedEventArgs e)
    {
        if (InstallationService.IsAutoStartEnabled())
        {
            var r = InstallationService.DisableAutoStart();
            MessageBox.Show(r.Message, "自启动");
        }
        else
        {
            if (!EnsureAdminOrElevate("--install")) return;
            var r = InstallationService.EnableAutoStart();
            MessageBox.Show(r.Message, "自启动");
        }
        App.Config.StartWithWindows = InstallationService.IsAutoStartEnabled();
        App.Config.Save();
        RefreshStatus();
    }

    private void BtnResetPan_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrElevate("--install")) return;
        var r = InstallationService.ResetPanAdapter();
        MessageBox.Show(r.Message, "重置蓝牙 PAN 适配器", MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info(r.Message);
    }

    private void BtnOpenFolder_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(AppConfig.DataDir) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(ex.Message); }
    }

    private void BtnSaveAdvanced_Click(object sender, RoutedEventArgs e)
    {
        if (int.TryParse(TxtPollMs.Text, out var poll)) App.Config.PollIntervalMs = Math.Clamp(poll, 500, 30000);
        if (int.TryParse(TxtReconnectSec.Text, out var recon)) App.Config.ReconnectIntervalSec = Math.Clamp(recon, 5, 600);
        if (int.TryParse(TxtUnlockRssi.Text, out var rssi)) App.Config.UnlockRssiThreshold = Math.Clamp(rssi, -100, -20);
        if (int.TryParse(TxtGraceSec.Text, out var grace)) App.Config.LockGraceSec = Math.Clamp(grace, 0, 120);
        App.Config.LockRssiThreshold = App.Config.UnlockRssiThreshold - 10;
        App.Config.Save();
        App.Log.Info("高级参数已保存");
        MessageBox.Show("已保存高级参数", "提示");
    }

    private void RefreshPreview()
    {
        try
        {
            var path = LockScreenHintService.GeneratePreview(TxtHintTitle.Text, TxtHintSub.Text);
            HintPreview.Source = new System.Windows.Media.Imaging.BitmapImage(new Uri(path));
        }
        catch { }
    }

    private void RefreshAll()
    {
        if (!_uiReady) return;
        RefreshStatus();
        RefreshDevices();
        RefreshPreview();
        CredStatus.Text = CredentialService.HasCredential
            ? "✔ 已保存加密凭据（DPAPI 机器范围）" : "尚未保存 Windows 解锁凭据";
        CpPathText.Text = "目标路径：" + AppConfig.CpDllPath;
    }

    private void RefreshStatus()
    {
        if (!_uiReady) return;
        var st = App.Monitor.State;
        bool active = App.Config.Enabled && !App.Monitor.Paused;
        bool noDevices = App.Config.AuthorizedDevices.Count == 0;
        StatusDot.Fill = !active ? Brushes.SlateGray
            : st == PresenceState.Present ? Brushes.Green
            : noDevices ? Brushes.DodgerBlue : Brushes.OrangeRed;
        StatusTitle.Text = !active ? (App.Monitor.Paused ? "监控已暂停" : "监控未启用")
            : st == PresenceState.Present ? "授权设备在场 · 可解锁"
            : noDevices ? "等待授权设备（尚未添加白名单）"
            : "授权设备不在附近 · 已保护";
        StatusDetail.Text = App.Monitor.Detail;
        StatusMac.Text = $"授权设备：{App.Config.AuthorizedDevices.Count} 台";
        StatusAdmin.Text = "权限：" + (InstallationService.IsAdmin() ? "管理员" : "普通用户");
        bool cpOk = InstallationService.IsCpRegistered();
        StatusCp.Text = "解锁组件：" + (cpOk ? "已安装" : "未安装");
        CpStatusText.Text = cpOk
            ? "✔ 凭据提供程序已注册，锁屏时自动校验授权手机在场状态并提交登录。"
            : (InstallationService.IsCpDllBuilt
                ? "⚠ BtUnlockCp.dll 已编译，但尚未注册。点击下方按钮安装。"
                : "⚠ 尚未编译 BtUnlockCp.dll。请先安装 Visual Studio Build Tools (C++ 桌面开发 + Windows SDK)，运行 scripts\\build-cp.cmd。");

        InstallStatus.Text =
            $"• 管理员权限：{(InstallationService.IsAdmin() ? "✔ 是" : "✘ 否（安装需提权）")}\n" +
            $"• 开机自启动：{(InstallationService.IsAutoStartEnabled() ? "✔ 已启用（登录时最高权限）" : "✘ 未启用")}\n" +
            $"• 凭据提供程序 DLL：{(InstallationService.IsCpDllBuilt ? "✔ 已编译" : "✘ 未编译（运行 scripts\\build-cp.cmd）")}\n" +
            $"• 凭据提供程序注册：{(cpOk ? "✔ 已注册" : "✘ 未注册")}\n" +
            $"• Windows 登录凭据：{(CredentialService.HasCredential ? "✔ 已加密保存" : "✘ 未保存")}\n" +
            $"• 锁屏功能提示：{(App.Config.ShowLockScreenHint ? "✔ 已启用" : "✘ 未启用")}（壁纸备份：{(LockScreenHintService.HasBackup ? "有" : "无")}）";
    }

    private void RefreshDevices()
    {
        if (!_uiReady) return;
        AuthorizedList.ItemsSource = App.Config.AuthorizedDevices.ToList();
        EmptyAuthHint.Visibility = App.Config.AuthorizedDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var authMacs = App.Config.AuthorizedDevices.Select(d => d.NormalizedMac).ToHashSet();
        var list = App.Monitor.Devices
            .Where(d => !authMacs.Contains(d.NormalizedMacKey()))
            .OrderByDescending(d => d.Connected).ThenByDescending(d => d.Paired)
            .ThenByDescending(d => d.Rssi).ToList();
        DiscoveredList.ItemsSource = list;
    }
}
