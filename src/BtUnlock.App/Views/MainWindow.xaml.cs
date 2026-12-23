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
    private DateTime _lastInstallCheck = DateTime.MinValue;
    private bool _cachedBgOk, _cachedCpOk;

    public MainWindow()
    {
        InitializeComponent();
        LogList.ItemsSource = App.Log.Entries;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshStatus();
        _timer.Start();

        App.Monitor.PresenceChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() => RefreshStatus()));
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
        ChkAutoUnlock.IsChecked = c.AutoUnlock;
        ChkAutoLock.IsChecked = c.AutoLock;
        ChkOnlyPhoneWearable.IsChecked = c.OnlyShowPhonesAndWearables;
        BtnPause.Content = App.Monitor.Paused ? "恢复检测" : "暂停检测";
        UpdateManualHints();
        var cred = CredentialService.Load();
        if (cred != null)
        {
            TxtUser.Text = cred.User;
        }
        else
        {
            // 自动预填当前 Windows 账户名，减少填错/漏填
            var identity = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            var slash = identity.IndexOf('\\');
            TxtUser.Text = slash >= 0 ? identity[(slash + 1)..] : identity;
        }
        CurrentAccountHint.Text = "当前登录账户：" + System.Security.Principal.WindowsIdentity.GetCurrent().Name +
                                  "（Microsoft 账户请填写邮箱及对应登录密码）";
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int idx))
        {
            Tabs.SelectedIndex = idx;
            foreach (var n in new[] { NavOverview, NavDevices, NavSecurity, NavInstall, NavHelp })
                n.IsDefault = ReferenceEquals(n, b);
            if (idx == 1) RefreshDevices();
            if (idx == 3) RefreshStatus(true);
        }
    }

    private void QuickToggle_Click(object sender, RoutedEventArgs e)
    {
        App.Config.AutoUnlock = ChkAutoUnlock.IsChecked == true;
        App.Config.AutoLock = ChkAutoLock.IsChecked == true;
        App.Config.Save();
        App.Log.Info("自动解锁设置已更新，立即生效");
        RefreshStatus(true);
    }

    private void BtnPause_Click(object sender, RoutedEventArgs e)
    {
        var next = !App.Monitor.Paused;
        App.Monitor.SetPaused(next);
        BtnPause.Content = next ? "恢复检测" : "暂停检测";
    }

    private void BtnLockNow_Click(object sender, RoutedEventArgs e)
    {
        App.Log.Info("已手动锁屏");
        BluetoothMonitor.LockWorkStation();
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        App.Log.Info("正在重新检测手机…");
        RefreshDevices();
    }

    private void BtnClearLog_Click(object sender, RoutedEventArgs e) => App.Log.Clear();

    private void ChkOnlyPhoneWearable_Click(object sender, RoutedEventArgs e)
    {
        App.Config.OnlyShowPhonesAndWearables = ChkOnlyPhoneWearable.IsChecked == true;
        App.Config.Save();
        RefreshDevices();
    }

    private void ManualInput_FocusChanged(object sender, RoutedEventArgs e) => UpdateManualHints();

    private void UpdateManualHints()
    {
        HintManualMac.Visibility = string.IsNullOrEmpty(TxtManualMac.Text) && !TxtManualMac.IsFocused
            ? Visibility.Visible : Visibility.Collapsed;
        HintManualName.Visibility = string.IsNullOrEmpty(TxtManualName.Text) && !TxtManualName.IsFocused
            ? Visibility.Visible : Visibility.Collapsed;
    }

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
        App.Log.Info($"已移除授权手机：{dev.Name}");
        RefreshAll();
    }

    private void BtnManualAdd_Click(object sender, RoutedEventArgs e)
    {
        if (!AuthorizedDevice.TryNormalize(TxtManualMac.Text, out var mac))
        {
            MessageBox.Show("请输入 12 位十六进制手机蓝牙地址，例如 AA:BB:CC:DD:EE:FF", "地址格式不正确");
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
            MessageBox.Show("这部手机已经授权过了", "提示");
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
        App.Log.Info($"已授权手机：{dev.Name}");
        RefreshAll();
    }

    private string FindDeviceName(string mac)
    {
        var norm = new string(mac.Where(char.IsAsciiHexDigit).ToArray()).ToUpperInvariant();
        return App.Monitor.Devices.FirstOrDefault(d => d.NormalizedMacKey() == norm)?.Name ?? norm;
    }

    private void BtnSaveCred_Click(object sender, RoutedEventArgs e)
    {
        TxtUser.BorderBrush = TxtPassword.BorderBrush = TxtPasswordPlain.BorderBrush =
            (System.Windows.Media.Brush)FindResource("Border");
        var pwd = CurrentPassword;
        var (ok, err) = CredentialService.Validate(TxtUser.Text, pwd, "");
        if (!ok)
        {
            if (string.IsNullOrWhiteSpace(TxtUser.Text))
            {
                TxtUser.BorderBrush = Brushes.Red;
                TxtUser.Focus();
            }
            else if (string.IsNullOrEmpty(pwd))
            {
                if (ChkShowPassword.IsChecked == true) TxtPasswordPlain.BorderBrush = Brushes.Red;
                else TxtPassword.BorderBrush = Brushes.Red;
                (ChkShowPassword.IsChecked == true
                    ? (System.Windows.Controls.Control)TxtPasswordPlain : TxtPassword).Focus();
            }
            CredStatus.Text = "✘ " + err;
            MessageBox.Show(err, "密码验证失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        CredentialService.Save(TxtUser.Text, pwd, "");
        TxtPassword.Clear();
        TxtPasswordPlain.Clear();
        App.Log.Info("Windows 登录密码已验证并加密保存");
        CredStatus.Text = "✔ 已保存密码，可以自动解锁";
        RefreshStatus(true);
    }

    /// <summary>当前实际输入的密码（明文显示与普通模式共用同一份内容）。</summary>
    private string CurrentPassword => ChkShowPassword.IsChecked == true
        ? TxtPasswordPlain.Text : TxtPassword.Password;

    private void ChkShowPassword_Changed(object sender, RoutedEventArgs e)
    {
        // WPF PasswordBox 无法通过 PasswordChar='\0' 显示明文（会变成空白），
        // 因此切换为独立的明文 TextBox 并保持内容同步。
        if (ChkShowPassword.IsChecked == true)
        {
            TxtPasswordPlain.Text = TxtPassword.Password;
            TxtPassword.Visibility = Visibility.Collapsed;
            TxtPasswordPlain.Visibility = Visibility.Visible;
            TxtPasswordPlain.Focus();
            TxtPasswordPlain.CaretIndex = TxtPasswordPlain.Text.Length;
        }
        else
        {
            TxtPassword.Password = TxtPasswordPlain.Text;
            TxtPasswordPlain.Clear();
            TxtPasswordPlain.Visibility = Visibility.Collapsed;
            TxtPassword.Visibility = Visibility.Visible;
            TxtPassword.Focus();
        }
    }

    private void BtnTestCred_Click(object sender, RoutedEventArgs e)
    {
        var cred = CredentialService.Load();
        if (cred == null) { MessageBox.Show("尚未保存 Windows 登录密码", "提示"); return; }
        var (ok, err) = CredentialService.Validate(cred.User, cred.Password, cred.Domain);
        MessageBox.Show(ok ? "✔ 密码正确，可以正常自动解锁" : "✘ " + err, "测试登录密码");
    }

    private void BtnDeleteCred_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("清除后手机靠近将无法自动解锁，确定清除已保存的 Windows 登录密码？", "确认",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        CredentialService.Delete();
        App.Log.Info("已清除 Windows 登录密码");
        RefreshAll();
    }

    /// <summary>返回 true 表示当前进程已具备权限可以继续执行；false 表示已启动提权进程，当前调用应中止。</summary>
    private bool EnsureAdminOrElevate(string arg)
    {
        if (InstallationService.IsAdmin()) return true;
        if (MessageBox.Show("此操作需要管理员权限，是否继续？", "需要管理员确认",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
        {
            InstallationService.RunElevated(arg);
            App.Log.Info("已请求管理员权限，请在弹出的窗口中完成确认");
        }
        return false;
    }

    private void BtnInstallCp_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrElevate("--elevate-install")) return;
        var r = InstallationService.InstallCredentialProvider();
        MessageBox.Show(r.Message, "解锁组件", MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info((r.Ok ? "✔ " : "✘ ") + r.Message);
        RefreshStatus(true);
    }

    private void BtnUninstallCp_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show("移除后锁屏界面将不再显示 BtUnlock 解锁选项，手机靠近也不能自动解锁。确定移除？",
                "确认移除解锁组件", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!EnsureAdminOrElevate("--elevate-uninstall")) return;
        var r = InstallationService.UninstallCredentialProvider();
        MessageBox.Show(r.Message, "解锁组件", MessageBoxButton.OK, MessageBoxImage.Information);
        App.Log.Info(r.Message);
        RefreshStatus(true);
    }

    private void BtnInstallAll_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrElevate("--install")) return;
        var r = InstallationService.FullInstall();
        MessageBox.Show(r.Message, "安装与修复结果", MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info("安装/修复：" + r.Message.Replace("\n", " | "));
        RefreshAll();
    }

    private void BtnUninstallAll_Click(object sender, RoutedEventArgs e)
    {
        var choice = MessageBox.Show(
            "卸载后将停止自动解锁与离开自动锁屏，并删除已保存的 Windows 登录密码。\n\n" +
            "是否同时删除已授权的手机列表？\n" +
            "「是」= 全部删除    「否」= 保留手机列表，方便以后重装    「取消」= 不卸载",
            "卸载 BtUnlock", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (choice == MessageBoxResult.Cancel) return;
        bool keepConfig = choice == MessageBoxResult.No;
        if (!EnsureAdminOrElevate("--uninstall" + (keepConfig ? " --keep-config" : ""))) return;
        var r = InstallationService.FullUninstall(keepConfig);
        MessageBox.Show(r.Message, "卸载完成", MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info("卸载：" + r.Message.Replace("\n", " | "));
        RefreshAll();
    }

    private void RefreshAll()
    {
        if (!_uiReady) return;
        RefreshStatus(true);
        RefreshDevices();
        CredStatus.Text = CredentialService.HasCredential
            ? "✔ 已保存密码，可以自动解锁" : "尚未保存密码，暂时无法自动解锁";
    }

    private void RefreshStatus(bool forceInstallCheck = false)
    {
        if (!_uiReady) return;
        var st = App.Monitor.State;
        bool paused = App.Monitor.Paused;
        int authCount = App.Config.AuthorizedDevices.Count;
        if (forceInstallCheck || (DateTime.Now - _lastInstallCheck).TotalSeconds >= 10)
        {
            _lastInstallCheck = DateTime.Now;
            _cachedCpOk = InstallationService.IsCpRegistered();
            _cachedBgOk = InstallationService.IsBackgroundMonitorActive();
        }
        bool cpOk = _cachedCpOk;
        bool bgOk = _cachedBgOk;
        bool credOk = CredentialService.HasCredential;
        bool ready = cpOk && bgOk && credOk && authCount > 0;

        StatusDot.Fill = paused ? Brushes.SlateGray
            : st == PresenceState.Present ? Brushes.Green
            : authCount == 0 ? Brushes.DodgerBlue : Brushes.OrangeRed;
        StatusTitle.Text = paused ? "已暂停检测"
            : st == PresenceState.Present ? "手机在附近 · 可以解锁"
            : authCount == 0 ? "还没有授权手机"
            : "手机不在附近 · 已保护";
        StatusDetail.Text = App.Monitor.Detail;
        StatusDevices.Text = $"已授权手机：{authCount} 台";
        StatusReady.Text = "自动解锁：" + (ready ? "已就绪" : "还需完成设置");

        CpStatusText.Text = cpOk
            ? "✔ 已安装。锁屏或开机登录界面会显示 BtUnlock 选项，手机靠近后点「立即解锁」按钮即可进入桌面。"
            : "⚠ 尚未安装。点击「安装解锁组件」并按提示确认，下次锁屏即可生效。";

        var missing = new List<string>();
        if (!cpOk) missing.Add("安装解锁组件");
        if (!bgOk) missing.Add("启用后台服务");
        if (!credOk) missing.Add("保存 Windows 密码");
        if (authCount == 0) missing.Add("授权手机");
        InstallSummary.Text = ready
            ? "✔ 已安装完成，可以关闭本窗口，无需保持运行"
            : "还差 " + missing.Count + " 步：" + string.Join("、", missing);
        InstallStatus.Text =
            $"• 锁屏解锁组件：{(cpOk ? "✔ 已安装" : "✘ 未安装")}\n" +
            $"• 后台自动服务：{(bgOk ? "✔ 已启用" : "✘ 未启用")}\n" +
            $"• Windows 登录密码：{(credOk ? "✔ 已保存" : "✘ 未保存")}\n" +
            $"• 授权手机：{(authCount > 0 ? $"✔ {authCount} 台" : "✘ 尚未添加")}";
    }

    private void RefreshDevices()
    {
        if (!_uiReady) return;
        AuthorizedList.ItemsSource = App.Config.AuthorizedDevices.ToList();
        EmptyAuthHint.Visibility = App.Config.AuthorizedDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var authMacs = App.Config.AuthorizedDevices.Select(d => d.NormalizedMac).ToHashSet();
        bool onlyPhones = App.Config.OnlyShowPhonesAndWearables;
        var list = App.Monitor.Devices
            .Where(d => !authMacs.Contains(d.NormalizedMacKey()))
            .Where(d => !onlyPhones || d.IsPhoneOrWearable)
            .OrderByDescending(d => d.Connected).ThenByDescending(d => d.Paired)
            .ThenByDescending(d => d.Rssi).ToList();
        DiscoveredList.ItemsSource = list;
    }
}
