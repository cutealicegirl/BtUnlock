using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BtUnlock.Models;
using BtUnlock.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using CheckBox = System.Windows.Controls.CheckBox;

namespace BtUnlock.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _bgSaveTimer;
    private bool _uiReady;
    private DateTime _lastInstallCheck = DateTime.MinValue;
    private bool _installCheckBusy;
    private bool _cachedBgOk, _cachedCpOk;
    private bool _loadingAppearance;
    private string _lastDevicesSig = "";
    private BitmapImage? _bgBitmap;
    private string _bgBitmapPath = "";
    private bool _lastVisible = true;

    public MainWindow()
    {
        InitializeComponent();
        LogList.ItemsSource = App.Log.Entries;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => RefreshStatus();
        _timer.Start();

        // 窗口不可见/最小化时降频刷新，后台不占用额外界面资源
        IsVisibleChanged += (_, _) => OnWindowVisibilityChanged();
        StateChanged += (_, _) => OnWindowVisibilityChanged();

        _bgSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _bgSaveTimer.Tick += (_, _) =>
        {
            _bgSaveTimer.Stop();
            try { App.Config.Save(); } catch { }
        };

        App.Monitor.PresenceChanged += (_, _) => Dispatcher.BeginInvoke(new Action(() => RefreshStatus()));
        App.Monitor.DevicesUpdated += () => Dispatcher.BeginInvoke(RefreshDevices);
        L.Changed += () => Dispatcher.BeginInvoke(ApplyLanguage);
        Loaded += (_, _) =>
        {
            _uiReady = true;
            LoadConfigToUi();
            ApplyLanguage();
            RefreshAll();
            OnWindowVisibilityChanged();
        };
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

    private void OnWindowVisibilityChanged()
    {
        if (!_uiReady) return;
        bool visible = IsVisible && WindowState != WindowState.Minimized;
        if (visible == _lastVisible) return;
        _lastVisible = visible;
        _timer.Interval = TimeSpan.FromSeconds(visible ? 1 : 3);
        if (visible) RefreshStatus(true);
    }

    private void LoadConfigToUi()
    {
        var c = App.Config;
        ChkAutoUnlock.IsChecked = c.AutoUnlock;
        ChkAutoLock.IsChecked = c.AutoLock;
        ChkOnlyPhoneWearable.IsChecked = c.OnlyShowPhonesAndWearables;
        ChkStartup.IsChecked = InstallationService.IsStartWithWindows();
        NavOverview.IsDefault = true;
        foreach (ComboBoxItem item in CmbLanguage.Items)
            if (item.Tag?.ToString() == L.Language) CmbLanguage.SelectedItem = item;
        LoadAppearanceToUi();
        UpdateManualHints();

        var cred = CredentialService.Load();
        if (cred != null)
        {
            TxtUser.Text = cred.User;
        }
        else
        {
            var identity = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
            var slash = identity.IndexOf('\\');
            TxtUser.Text = slash >= 0 ? identity[(slash + 1)..] : identity;
        }
        CurrentAccountHint.Text = L.Fmt("current_account", System.Security.Principal.WindowsIdentity.GetCurrent().Name);
    }

    private void LoadAppearanceToUi()
    {
        _loadingAppearance = true;
        var c = App.Config;
        foreach (ComboBoxItem item in CmbBgMode.Items)
            if (item.Tag?.ToString() == c.BackgroundMode) CmbBgMode.SelectedItem = item;
        if (CmbBgMode.SelectedItem == null) CmbBgMode.SelectedIndex = 0;
        CmbBgColor.Text = c.BackgroundColor;
        TxtBgImage.Text = c.BackgroundImagePath;
        SldBgOpacity.Value = Math.Clamp(c.BackgroundOpacity, 0.1, 1.0);
        TxtBgOpacity.Text = $"{(int)(SldBgOpacity.Value * 100)}%";
        RowBgColor.Visibility = c.BackgroundMode == "image" ? Visibility.Collapsed : Visibility.Visible;
        RowBgImage.Visibility = c.BackgroundMode == "image" ? Visibility.Visible : Visibility.Collapsed;
        ApplyBackground();
        _loadingAppearance = false;
    }

    private void ApplyBackground()
    {
        var c = App.Config;
        Brush brush;
        if (c.BackgroundMode == "image" && !string.IsNullOrWhiteSpace(c.BackgroundImagePath) &&
            File.Exists(c.BackgroundImagePath))
        {
            // 图片只加载一次并缓存；拖动透明度滑块时不再重复读取磁盘和解码大图
            if (_bgBitmap == null || !string.Equals(_bgBitmapPath, c.BackgroundImagePath, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var bi = new BitmapImage();
                    bi.BeginInit();
                    bi.CacheOption = BitmapCacheOption.OnLoad;
                    bi.UriSource = new Uri(c.BackgroundImagePath, UriKind.Absolute);
                    bi.EndInit();
                    bi.Freeze();
                    _bgBitmap = bi;
                    _bgBitmapPath = c.BackgroundImagePath;
                }
                catch { _bgBitmap = null; _bgBitmapPath = ""; }
            }
            brush = _bgBitmap != null
                ? new ImageBrush(_bgBitmap) { Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA));
        }
        else
        {
            Color color;
            try { color = (Color)ColorConverter.ConvertFromString(c.BackgroundColor); }
            catch { color = Color.FromRgb(0xF4, 0xF6, 0xFA); }
            brush = new SolidColorBrush(color);
        }
        brush.Opacity = Math.Clamp(c.BackgroundOpacity, 0.1, 1.0);
        BgLayer.Background = brush;
    }

    private void ApplyLanguage()
    {
        foreach (var el in Descendants<FrameworkElement>(this))
        {
            if (string.IsNullOrEmpty(el.Uid)) continue;
            if (el is TextBlock tb) tb.Text = L.Get(el.Uid);
            else if (el is Button btn) btn.Content = L.Get(el.Uid);
            else if (el is CheckBox cb) cb.Content = L.Get(el.Uid);
        }
        Title = L.Get("app_name") + " · " + L.Get("app_subtitle");
        if (CmbBgMode.Items.Count >= 2)
        {
            ((ComboBoxItem)CmbBgMode.Items[0]).Content = L.Get("bg_solid");
            ((ComboBoxItem)CmbBgMode.Items[1]).Content = L.Get("bg_image");
        }
        BtnPause.Content = L.Get(App.Monitor.Paused ? "btn_resume" : "btn_pause");
        BtnPause.ToolTip = L.Get("tip_pause");
        BtnLockNow.ToolTip = L.Get("tip_lock");
        BtnRescan.ToolTip = L.Get("tip_rescan");
        ChkAutoUnlock.ToolTip = L.Get("tip_auto_unlock");
        ChkAutoLock.ToolTip = L.Get("tip_auto_lock");
        ChkStartup.ToolTip = L.Get("tip_startup");
        ChkOnlyPhoneWearable.ToolTip = L.Get("tip_only_phone");
        BtnPickImage.ToolTip = L.Get("bg_pick");
        BtnClearImage.ToolTip = L.Get("bg_clear");
        BtnSaveCred.ToolTip = L.Get("tip_save_pwd");
        BtnTestCred.ToolTip = L.Get("tip_test_pwd");
        BtnDeleteCred.ToolTip = L.Get("tip_delete_pwd");
        BtnInstallAll.ToolTip = L.Get("tip_install_all");
        BtnUninstallAll.ToolTip = L.Get("tip_uninstall_all");
        BtnInstallCp.ToolTip = L.Get("tip_install_cp");
        BtnUninstallCp.ToolTip = L.Get("tip_uninstall_cp");
        TipActions.Text = "• " + L.Get("tip_pause") + "\n• " + L.Get("tip_lock") + "\n• " + L.Get("tip_rescan");
        TipStartup.Text = L.Get("tip_startup");
        CurrentAccountHint.Text = L.Fmt("current_account", System.Security.Principal.WindowsIdentity.GetCurrent().Name);
        UpdateManualHints();
        _lastDevicesSig = "";
        RefreshStatus(true);
        RefreshDevices();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T t) yield return t;
            foreach (var sub in Descendants<T>(child)) yield return sub;
        }
    }

    private void CmbLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || CmbLanguage.SelectedItem is not ComboBoxItem item) return;
        var lang = item.Tag?.ToString() ?? "zh";
        L.SetLanguage(lang);
        App.Config.Language = lang;
        App.Config.Save();
        App.Log.Info(L.Get("log_lang_changed"));
    }

    private void CmbBgMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loadingAppearance || CmbBgMode.SelectedItem is not ComboBoxItem item) return;
        App.Config.BackgroundMode = item.Tag?.ToString() ?? "solid";
        RowBgColor.Visibility = App.Config.BackgroundMode == "image" ? Visibility.Collapsed : Visibility.Visible;
        RowBgImage.Visibility = App.Config.BackgroundMode == "image" ? Visibility.Visible : Visibility.Collapsed;
        ApplyBackground();
        App.Config.Save();
    }

    private void CmbBgColor_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _loadingAppearance) return;
        var text = CmbBgColor.Text;
        int hash = text.IndexOf('#');
        if (hash >= 0) text = text[hash..];
        App.Config.BackgroundColor = text.Trim();
        ApplyBackground();
        _bgSaveTimer.Stop();
        _bgSaveTimer.Start();
    }

    private void BtnPickImage_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L.Get("bg_pick"),
            Filter = "Image (*.png;*.jpg;*.jpeg;*.bmp;*.webp)|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files (*.*)|*.*"
        };
        if (dlg.ShowDialog() != true) return;
        App.Config.BackgroundImagePath = dlg.FileName;
        App.Config.BackgroundMode = "image";
        TxtBgImage.Text = dlg.FileName;
        foreach (ComboBoxItem item in CmbBgMode.Items)
            if (item.Tag?.ToString() == "image") CmbBgMode.SelectedItem = item;
        ApplyBackground();
        App.Config.Save();
        App.Log.Info(L.Get("log_bg_changed"));
    }

    private void BtnClearImage_Click(object sender, RoutedEventArgs e)
    {
        App.Config.BackgroundImagePath = "";
        TxtBgImage.Text = "";
        App.Config.Save();
        ApplyBackground();
    }

    private void SldBgOpacity_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_uiReady || _loadingAppearance) return;
        App.Config.BackgroundOpacity = SldBgOpacity.Value;
        TxtBgOpacity.Text = $"{(int)(SldBgOpacity.Value * 100)}%";
        ApplyBackground();
        _bgSaveTimer.Stop();
        _bgSaveTimer.Start();
    }

    private void ChkStartup_Click(object sender, RoutedEventArgs e)
    {
        var enable = ChkStartup.IsChecked == true;
        var r = InstallationService.SetStartWithWindows(enable);
        if (!r.Ok)
        {
            ChkStartup.IsChecked = !enable;
            MessageBox.Show(r.Message, L.Get("chk_startup"));
            return;
        }
        App.Config.StartWithWindows = enable;
        App.Config.Save();
        App.Log.Info(L.Get(enable ? "log_startup_on" : "log_startup_off"));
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
        App.Log.Info(L.Get("log_setting"));
        RefreshStatus(true);
    }

    private void BtnPause_Click(object sender, RoutedEventArgs e)
    {
        var next = !App.Monitor.Paused;
        App.Monitor.SetPaused(next);
        BtnPause.Content = L.Get(next ? "btn_resume" : "btn_pause");
    }

    private void BtnLockNow_Click(object sender, RoutedEventArgs e)
    {
        App.Log.Info(L.Get("log_locked"));
        // 独立进程异步锁屏，UI 线程立即返回，避免桌面切换时界面卡死
        SessionLocker.RequestInteractiveLock(App.Log);
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        App.Monitor.ResetDetectionClock();
        App.Log.Info(L.Get("log_detecting"));
        RefreshDevices();
        RefreshStatus();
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
        App.Log.Info(L.Fmt("msg_revoked", dev.Name));
        RefreshAll();
    }

    private void BtnManualAdd_Click(object sender, RoutedEventArgs e)
    {
        if (!AuthorizedDevice.TryNormalize(TxtManualMac.Text, out var mac))
        {
            MessageBox.Show(L.Get("msg_mac_format"), L.Get("app_name"));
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
            MessageBox.Show(L.Get("msg_already_auth"), L.Get("app_name"));
            return;
        }
        var key = new string(norm.Where(char.IsAsciiHexDigit).ToArray());
        var paired = App.Monitor.Devices.FirstOrDefault(d => d.NormalizedMacKey() == key);
        var dev = new AuthorizedDevice
        {
            Mac = norm,
            Name = string.IsNullOrWhiteSpace(name) ? (paired?.Name ?? norm) : name,
            IsPaired = paired?.Paired ?? false,
            ClassOfDevice = paired?.ClassOfDevice ?? 0,
            LastRssi = paired?.Rssi ?? -127
        };
        App.Config.AuthorizedDevices.Add(dev);
        App.Config.Save();
        App.Log.Info(L.Fmt("msg_granted", dev.Name));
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
            MessageBox.Show(err, L.Get("security_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        CredentialService.Save(TxtUser.Text, pwd, "");
        TxtPassword.Clear();
        TxtPasswordPlain.Clear();
        App.Log.Info("Windows 登录密码已验证并加密保存");
        CredStatus.Text = "✔ " + L.Get("cred_saved");
        RefreshStatus(true);
    }

    private string CurrentPassword => ChkShowPassword.IsChecked == true
        ? TxtPasswordPlain.Text : TxtPassword.Password;

    private void ChkShowPassword_Changed(object sender, RoutedEventArgs e)
    {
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
        if (cred == null) { MessageBox.Show(L.Get("msg_pwd_missing"), L.Get("app_name")); return; }
        var (ok, err) = CredentialService.Validate(cred.User, cred.Password, cred.Domain);
        MessageBox.Show(ok ? "✔ " + L.Get("msg_pwd_ok") : "✘ " + err, L.Get("btn_test_pwd"));
    }

    private void BtnDeleteCred_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(L.Get("msg_delete_pwd"), L.Get("app_name"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        CredentialService.Delete();
        App.Log.Info("已清除 Windows 登录密码");
        RefreshAll();
    }

    private bool EnsureAdminOrElevate(string arg)
    {
        if (InstallationService.IsAdmin()) return true;
        if (MessageBox.Show(L.Get("msg_need_admin"), L.Get("app_name"),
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
        MessageBox.Show(r.Message, L.Get("cp_title"), MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info((r.Ok ? "✔ " : "✘ ") + r.Message);
        RefreshStatus(true);
    }

    private void BtnUninstallCp_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(L.Get("msg_uninstall_cp"), L.Get("app_name"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!EnsureAdminOrElevate("--elevate-uninstall")) return;
        var r = InstallationService.UninstallCredentialProvider();
        MessageBox.Show(r.Message, L.Get("cp_title"), MessageBoxButton.OK, MessageBoxImage.Information);
        App.Log.Info(r.Message);
        RefreshStatus(true);
    }

    private void BtnInstallAll_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrElevate("--install")) return;
        var r = InstallationService.FullInstall();
        MessageBox.Show(r.Message, L.Get("install_title"), MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info("安装/修复：" + r.Message.Replace("\n", " | "));
        RefreshAll();
    }

    private void BtnUninstallAll_Click(object sender, RoutedEventArgs e)
    {
        var choice = MessageBox.Show(L.Get("msg_uninstall_all"), L.Get("app_name"),
            MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (choice == MessageBoxResult.Cancel) return;
        bool keepConfig = choice == MessageBoxResult.No;
        if (!EnsureAdminOrElevate("--uninstall" + (keepConfig ? " --keep-config" : ""))) return;
        var r = InstallationService.FullUninstall(keepConfig);
        MessageBox.Show(r.Message, L.Get("install_title"), MessageBoxButton.OK,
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
            ? "✔ " + L.Get("cred_saved") : L.Get("cred_not_saved");
    }

    private void RefreshStatus(bool forceInstallCheck = false)
    {
        if (!_uiReady) return;
        var st = App.Monitor.State;
        bool paused = App.Monitor.Paused;
        int authCount = App.Config.AuthorizedDevices.Count;
        // schtasks 查询会创建子进程，绝不能在 1 秒 UI 定时器里同步执行；
        // 放到后台任务并缓存结果，界面始终只读缓存
        if (!_installCheckBusy &&
            (forceInstallCheck || (DateTime.Now - _lastInstallCheck).TotalSeconds >= 30))
        {
            _installCheckBusy = true;
            _lastInstallCheck = DateTime.Now;
            _ = Task.Run(() =>
            {
                bool cp = InstallationService.IsCpRegistered();
                bool bg = InstallationService.IsBackgroundMonitorActive();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _cachedCpOk = cp;
                    _cachedBgOk = bg;
                    _installCheckBusy = false;
                    if (_uiReady) RefreshStatus();
                }));
            });
        }
        bool cpOk = _cachedCpOk;
        bool bgOk = _cachedBgOk;
        bool credOk = CredentialService.HasCredential;
        bool ready = cpOk && bgOk && credOk && authCount > 0;

        StatusDot.Fill = paused ? Brushes.SlateGray
            : st == PresenceState.Present ? Brushes.Green
            : authCount == 0 ? Brushes.DodgerBlue : Brushes.OrangeRed;
        StatusTitle.Text = paused ? L.Get("status_paused")
            : st == PresenceState.Present ? L.Get("status_present")
            : authCount == 0 ? L.Get("status_no_auth") : L.Get("status_absent");
        StatusDetail.Text = App.Monitor.Detail;
        StatusDevices.Text = L.Fmt("status_auth_count", authCount);
        StatusReady.Text = L.Fmt("status_ready", ready ? L.Get("ready_yes") : L.Get("ready_no"));
        TxtLastDetect.Text = App.Monitor.LastDetectionSeconds >= 0
            ? L.Fmt("detect_last", App.Monitor.LastDetectionSeconds) : L.Get("detect_none");
        TxtAvgDetect.Text = App.Monitor.AverageDetectionSeconds >= 0
            ? L.Fmt("detect_avg", App.Monitor.AverageDetectionSeconds) : L.Get("detect_none");
        BtnPause.Content = L.Get(paused ? "btn_resume" : "btn_pause");

        CpStatusText.Text = L.Get(cpOk ? "cp_ok" : "cp_no");

        var missing = new List<string>();
        if (!cpOk) missing.Add(L.Get("install_missing_item"));
        if (!bgOk) missing.Add(L.Get("install_missing_bg"));
        if (!credOk) missing.Add(L.Get("install_missing_cred"));
        if (authCount == 0) missing.Add(L.Get("install_missing_auth"));
        InstallSummary.Text = ready
            ? "✔ " + L.Get("install_summary_ok")
            : L.Fmt("install_summary_missing", missing.Count, string.Join("、", missing));
        InstallStatus.Text =
            L.Fmt("install_line_cp", (cpOk ? "✔ " + L.Get("yes_done") : "✘ " + L.Get("no_done"))) + "\n" +
            L.Fmt("install_line_bg", (bgOk ? "✔ " + L.Get("yes_on") : "✘ " + L.Get("no_on"))) + "\n" +
            L.Fmt("install_line_cred", (credOk ? "✔ " + L.Get("yes_saved") : "✘ " + L.Get("no_saved"))) + "\n" +
            L.Fmt("install_line_auth", (authCount > 0 ? $"✔ {authCount}" : "✘ " + L.Get("no_done")));
    }

    private void RefreshDevices()
    {
        if (!_uiReady) return;
        var authDevices = App.Config.AuthorizedDevices.ToList();
        var authMacs = authDevices.Select(d => d.NormalizedMac).ToHashSet();
        bool onlyPhones = App.Config.OnlyShowPhonesAndWearables;
        // 修复：已授权设备仍显示在附近与已配对列表中，并标注「已授权」与 MAC，方便核对
        var list = App.Monitor.Devices
            .Where(d => !onlyPhones || d.IsPhoneOrWearable)
            .OrderByDescending(d => authMacs.Contains(d.NormalizedMacKey()))
            .ThenByDescending(d => d.Connected).ThenByDescending(d => d.Paired)
            .ThenByDescending(d => d.Rssi).ToList();

        // 只有列表内容真正变化时才重建 ItemsSource，避免每秒触发 WPF 全表重绘
        var sig = string.Join("|", authDevices.Select(d => d.NormalizedMac)) + "#" +
                  (onlyPhones ? "1" : "0") + "#" +
                  string.Join("|", list.Select(d =>
                      $"{d.NormalizedMacKey()}:{d.Name}:{(d.Connected ? 1 : 0)}{(d.Paired ? 1 : 0)}:{d.Rssi}:{(authMacs.Contains(d.NormalizedMacKey()) ? 1 : 0)}"));
        if (sig == _lastDevicesSig) return;
        _lastDevicesSig = sig;

        AuthorizedList.ItemsSource = authDevices;
        EmptyAuthHint.Visibility = authDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var d in list)
        {
            bool isAuth = authMacs.Contains(d.NormalizedMacKey());
            d.AuthMarkText = isAuth ? L.Get("btn_granted") : "";
            d.CanGrant = !isAuth;
        }
        DiscoveredList.ItemsSource = list;
    }
}
