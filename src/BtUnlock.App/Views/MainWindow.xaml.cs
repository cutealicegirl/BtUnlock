using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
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
    private InstallState _cachedInstall = new(false, "", false, false, false, false);
    private bool _loadingAppearance;
    private string _lastDevicesSig = "";
    private BitmapImage? _bgBitmap;
    private string _bgBitmapPath = "";
    private bool _lastVisible = true;
    // 图片亮度分布与对应的文字柔光：随所选图片自动切换深色字/浅色字及自适应对比度
    private BackgroundAnalysis _bgAnalysis = new(0.92, 1, 0, 0);
    private DropShadowEffect? _textHalo;
    private bool _darkText = true;

    private readonly record struct BackgroundAnalysis(
        double Mean, double LightRatio, double DarkRatio, double ContrastRisk);

    /// <summary>把图片缩到 48x48 采样相对亮度分布（0=纯黑，1=纯白）。
    /// 除平均亮度外还统计亮区/暗区占比与离散度，避免大块亮斑或暗块把平均亮度带偏，
    /// 从而让深色背景上的浅色文字与语义色对比度自适应更稳。</summary>
    private static BackgroundAnalysis AnalyzeBackground(BitmapSource src)
    {
        const double fallback = 0.92;
        try
        {
            if (src.PixelWidth < 1 || src.PixelHeight < 1)
                return new BackgroundAnalysis(fallback, 1, 0, 0);
            var scaled = new TransformedBitmap(src,
                new ScaleTransform(48.0 / src.PixelWidth, 48.0 / src.PixelHeight));
            var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgr32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var px = new byte[w * h * 4];
            bgra.CopyPixels(px, w * 4, 0);
            double sum = 0, sumSq = 0;
            int light = 0, dark = 0, n = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                // Bgr32 顺序：B, G, R, 保留
                double r = px[i + 2] / 255.0, g = px[i + 1] / 255.0, b = px[i] / 255.0;
                double y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
                sum += y;
                sumSq += y * y;
                if (y >= 0.55) light++;
                if (y <= 0.35) dark++;
                n++;
            }
            if (n == 0) return new BackgroundAnalysis(fallback, 1, 0, 0);
            double mean = Math.Clamp(sum / n, 0, 1);
            double stdDev = Math.Sqrt(Math.Max(0, sumSq / n - mean * mean));
            double lightRatio = (double)light / n;
            double darkRatio = (double)dark / n;
            // 两极化比例 + 离散度共同衡量「同一界面既有亮斑又有暗块」的风险
            double mix = 2 * Math.Min(lightRatio, darkRatio);
            double risk = Math.Clamp(0.65 * mix + 0.7 * stdDev, 0, 1);
            return new BackgroundAnalysis(mean, lightRatio, darkRatio, risk);
        }
        catch { return new BackgroundAnalysis(fallback, 1, 0, 0); }
    }

    public MainWindow()
    {
        InitializeComponent();
        TxtVersion.Text = "v" + App.Version;
        LogList.ItemsSource = App.Log.Entries;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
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
        // 每次产生新的识别耗时样本（靠近确认 / 完成一次解锁）立即刷新状态页备注
        App.Monitor.StatsChanged += () => Dispatcher.BeginInvoke(new Action(() => RefreshStatus()));
        App.Monitor.DevicesUpdated += () => Dispatcher.BeginInvoke(RefreshDevices);
        L.Changed += () => Dispatcher.BeginInvoke(ApplyLanguage);
        // 切换标签时新生成的 TextBlock 需要同步文字与图片背景柔光，避免未翻译或看不清
        Tabs.SelectionChanged += (_, _) =>
        {
            if (!_uiReady) return;
            ApplyStaticTexts();
            ApplySkin();
            if (Tabs.SelectedIndex == 0) RefreshStatus();
        };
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
        _timer.Interval = TimeSpan.FromSeconds(visible ? 0.5 : 3);
        if (visible) RefreshStatus(true);
    }

    private void LoadConfigToUi()
    {
        var c = App.Config;
        ChkAutoUnlock.IsChecked = c.AutoUnlock;
        ChkAutoLock.IsChecked = c.AutoLock;
        ChkDetection.IsChecked = !App.Monitor.Paused;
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
                    _bgAnalysis = AnalyzeBackground(_bgBitmap);
                }
                catch { _bgBitmap = null; _bgBitmapPath = ""; _bgAnalysis = new BackgroundAnalysis(0.92, 1, 0, 0); }
            }
            brush = _bgBitmap != null
                ? new ImageBrush(_bgBitmap) { Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA));
        }
        else
        {
            _bgAnalysis = new BackgroundAnalysis(0.92, 1, 0, 0);
            Color color;
            try { color = (Color)ColorConverter.ConvertFromString(c.BackgroundColor); }
            catch { color = Color.FromRgb(0xF4, 0xF6, 0xFA); }
            brush = new SolidColorBrush(color);
        }
        brush.Opacity = Math.Clamp(c.BackgroundOpacity, 0.1, 1.0);
        BgLayer.Background = brush;
        ApplySkin();
    }

    /// <summary>图片背景模式下去除全部分区框与底色，让文字与按钮直接浮现在图片上；
    /// 同时按图片明暗自动选择文字/柔光配色与对比度层，保证任意图片上都清晰可读。</summary>
    private void ApplySkin()
    {
        bool floating = App.Config.BackgroundMode == "image" &&
                        !string.IsNullOrWhiteSpace(App.Config.BackgroundImagePath) &&
                        File.Exists(App.Config.BackgroundImagePath);
        var res = Application.Current.Resources;

        // 亮图 → 深色文字 + 白色柔光；暗图 → 高亮浅色文字 + 深色柔光与更强遮罩。
        // 有效亮度综合平均亮度与亮区占比，避免深色底图上的局部亮斑把文字方案带偏。
        double lum = floating ? _bgAnalysis.Mean * 0.72 + _bgAnalysis.LightRatio * 0.28 : 0.92;
        _darkText = lum >= 0.52;
        Color main = _darkText ? Color.FromRgb(0x0A, 0x12, 0x20) : Colors.White;
        Color sub = _darkText ? Color.FromRgb(0x22, 0x31, 0x45) : Color.FromRgb(0xEC, 0xF3, 0xFC);
        Color accent = _darkText ? Color.FromRgb(0x04, 0x6C, 0x52) : Color.FromRgb(0x6E, 0xE7, 0xB7);
        Color warn = _darkText ? Color.FromRgb(0x8A, 0x2B, 0x0B) : Color.FromRgb(0xFF, 0xE0, 0x9B);
        Color danger = _darkText ? Color.FromRgb(0x8F, 0x14, 0x14) : Color.FromRgb(0xFF, 0xCD, 0xCD);

        res["Card"] = floating ? Brushes.Transparent : new SolidColorBrush(Colors.White);
        res["Border"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xE9, 0xED, 0xF3));
        res["TextMain"] = new SolidColorBrush(floating ? main : Color.FromRgb(0x11, 0x18, 0x27));
        res["TextSub"] = new SolidColorBrush(floating ? sub : Color.FromRgb(0x6B, 0x72, 0x80));
        res["CardBorderThickness"] = floating ? new Thickness(0) : new Thickness(1);
        // 深色图片用淡黑底托住亮绿强调字，浅色图片用淡白底托住深绿强调字
        res["AccentSoft"] = floating
            ? (_darkText
                ? new SolidColorBrush(Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0x66, 0x02, 0x06, 0x0E)))
            : new SolidColorBrush(Color.FromRgb(0xE7, 0xF8, 0xF1));
        res["AccentText"] = new SolidColorBrush(floating ? accent : Color.FromRgb(0x05, 0x96, 0x69));
        // 下拉项不在主窗口对比层之下，需要自带随明暗切换的不透明底色保证可读
        res["PopupBg"] = floating
            ? (_darkText
                ? new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0xF2, 0x0B, 0x12, 0x1E)))
            : new SolidColorBrush(Colors.White);
        res["NavHoverBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
        res["SidebarBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Colors.White);
        res["SideChipBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9));
        res["SideText"] = new SolidColorBrush(floating ? main : Color.FromRgb(0x33, 0x41, 0x55));
        res["SideTextSub"] = new SolidColorBrush(floating ? sub : Color.FromRgb(0x94, 0xA3, 0xB8));
        res["SideTipSub"] = new SolidColorBrush(floating ? sub : Color.FromRgb(0x64, 0x74, 0x8B));
        res["SideTipAccent"] = new SolidColorBrush(floating ? accent : Color.FromRgb(0x05, 0x96, 0x69));
        res["ChipBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xF3, 0xF6, 0xFA));
        res["RowBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xFA, 0xFB, 0xFD));
        res["TypeBadgeBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xE0, 0xF2, 0xFE));
        res["TypeBadgeFg"] = new SolidColorBrush(floating ? main : Color.FromRgb(0x03, 0x69, 0xA1));
        res["WarnBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xFF, 0xFB, 0xEB));
        // 重点提示横幅在图片背景上也保留琥珀底色，避免无底色的警示块不够醒目
        res["AlertBg"] = floating
            ? (_darkText
                ? new SolidColorBrush(Color.FromArgb(0xDC, 0xFF, 0xFB, 0xEB))
                : new SolidColorBrush(Color.FromArgb(0xE6, 0x3A, 0x26, 0x0A)))
            : new SolidColorBrush(Color.FromRgb(0xFF, 0xFB, 0xEB));
        res["WarnBorder"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xFD, 0xE6, 0x8A));
        res["WarnFg"] = new SolidColorBrush(floating ? warn : Color.FromRgb(0xB4, 0x53, 0x09));
        res["WarnText"] = new SolidColorBrush(floating ? main : Color.FromRgb(0x92, 0x40, 0x0E));
        res["DisclaimBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
        res["DisclaimBorder"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA));
        res["DisclaimFg"] = new SolidColorBrush(floating ? danger : Color.FromRgb(0xB9, 0x1C, 0x1C));
        res["DisclaimText"] = new SolidColorBrush(floating ? main : Color.FromRgb(0x99, 0x1B, 0x1B));
        res["InputBg"] = floating ? Brushes.Transparent : new SolidColorBrush(Colors.White);
        res["TrackOff"] = floating ? new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8)) : new SolidColorBrush(Color.FromRgb(0xD1, 0xD9, 0xE4));

        // 动态状态文字的语义色：浅色主题用高对比实色，图片背景按明暗微调，
        // 所有状态文字通过 SetResourceReference / DynamicResource 绑定，切换背景后自动跟随
        res["StateOk"] = new SolidColorBrush(floating
            ? (_darkText ? Color.FromRgb(0x04, 0x6C, 0x52) : Color.FromRgb(0x7D, 0xEE, 0xC0))
            : Color.FromRgb(0x05, 0x96, 0x69));
        res["StatePaired"] = new SolidColorBrush(floating
            ? (_darkText ? Color.FromRgb(0x0E, 0x74, 0x90) : Color.FromRgb(0x67, 0xE8, 0xF9))
            : Color.FromRgb(0x08, 0x91, 0xB2));
        res["StateAuth"] = new SolidColorBrush(floating
            ? (_darkText ? Color.FromRgb(0x6D, 0x28, 0xD9) : Color.FromRgb(0xDD, 0xD6, 0xFE))
            : Color.FromRgb(0x7C, 0x3A, 0xED));
        res["StateWarn"] = new SolidColorBrush(floating
            ? (_darkText ? Color.FromRgb(0x8A, 0x2B, 0x0B) : Color.FromRgb(0xFF, 0xE0, 0x9B))
            : Color.FromRgb(0xB4, 0x53, 0x09));
        res["StateError"] = new SolidColorBrush(floating
            ? (_darkText ? Color.FromRgb(0x8F, 0x14, 0x14) : Color.FromRgb(0xFF, 0xCD, 0xCD))
            : Color.FromRgb(0xDC, 0x26, 0x26));
        res["StateInfo"] = new SolidColorBrush(floating
            ? (_darkText ? Color.FromRgb(0x07, 0x59, 0x85) : Color.FromRgb(0x93, 0xC5, 0xFD))
            : Color.FromRgb(0x03, 0x69, 0xA1));
        res["StateMuted"] = new SolidColorBrush(floating
            ? (_darkText ? Color.FromRgb(0x1E, 0x2B, 0x3D) : Color.FromRgb(0xC7, 0xD2, 0xE0))
            : Color.FromRgb(0x64, 0x74, 0x8B));

        // 深色图片叠加更明显的暗层压住局部亮斑，让浅色文字与语义色始终有足够对比；
        // 浅色图片只需轻度白层托底；中间调或明暗混杂图片的遮罩与文字柔光同步加强
        double mid = floating ? Math.Clamp(1.0 - Math.Abs(lum - 0.5) / 0.5, 0, 1) : 0;
        double risk = floating ? _bgAnalysis.ContrastRisk : 0;
        if (floating)
        {
            double strength = _darkText
                ? 0.08 + 0.22 * mid + 0.18 * risk
                : 0.32 + 0.18 * mid + 0.16 * risk;
            byte alpha = (byte)Math.Round(255 * Math.Clamp(strength, 0.06, 0.62));
            ContrastLayer.Background = new SolidColorBrush(_darkText
                ? Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(alpha, 0x02, 0x06, 0x0E));
            _textHalo = new DropShadowEffect
            {
                Color = _darkText
                    ? Color.FromArgb(0xE8, 0xFF, 0xFF, 0xFF)
                    : Color.FromArgb(0xF2, 0x02, 0x06, 0x0E),
                BlurRadius = (_darkText ? 4.0 : 5.2) + 3.0 * mid + 2.0 * risk,
                ShadowDepth = 0,
                Opacity = (_darkText ? 0.82 : 0.92) + 0.08 * Math.Max(mid, risk),
                RenderingBias = RenderingBias.Quality
            };
            _textHalo.Freeze();
        }
        else
        {
            ContrastLayer.Background = Brushes.Transparent;
            _textHalo = null;
        }
        ApplyTextHalo(floating);
        _lastDevicesSig = "";
        _lastTodoSig = "";
        if (_uiReady)
        {
            RefreshStatus();
            RefreshDevices();
        }
    }

    /// <summary>把动态状态文字/指示点绑定到语义色资源，切换图片背景时自动跟随明暗变化。</summary>
    private static void SetStateBrush(FrameworkElement element, string resourceKey)
    {
        element.SetResourceReference(element is Ellipse
            ? Ellipse.FillProperty : TextBlock.ForegroundProperty, resourceKey);
    }

    /// <summary>给文字加自适应柔光描边；支持对动态生成的列表单独补光。</summary>
    private void ApplyTextHalo(bool? floating = null, DependencyObject? root = null)
    {
        bool on = floating ?? (App.Config.BackgroundMode == "image" &&
                               !string.IsNullOrWhiteSpace(App.Config.BackgroundImagePath) &&
                               File.Exists(App.Config.BackgroundImagePath));
        foreach (var tb in Descendants<TextBlock>(root ?? this))
            tb.Effect = on ? _textHalo : null;
    }

    /// <summary>按逻辑树遍历全部标签页的静态文案（未选中的 TabItem 不在可视化树中）。</summary>
    private static IEnumerable<T> LogicalDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject d)
            {
                if (d is T t) yield return t;
                foreach (var sub in LogicalDescendants<T>(d)) yield return sub;
            }
        }
    }

    private void ApplyStaticTexts()
    {
        foreach (var el in LogicalDescendants<FrameworkElement>(this))
        {
            if (string.IsNullOrEmpty(el.Uid)) continue;
            if (el is TextBlock tb) tb.Text = L.Get(el.Uid);
            else if (el is Button btn) btn.Content = L.Get(el.Uid);
            else if (el is CheckBox cb) cb.Content = L.Get(el.Uid);
        }
    }

    private void ApplyLanguage()
    {
        ApplyStaticTexts();
        Title = L.Get("app_name") + " · " + L.Get("app_subtitle") + " · v" + App.Version;
        if (CmbBgMode.Items.Count >= 2)
        {
            ((ComboBoxItem)CmbBgMode.Items[0]).Content = L.Get("bg_solid");
            ((ComboBoxItem)CmbBgMode.Items[1]).Content = L.Get("bg_image");
        }
        ChkDetection.ToolTip = L.Get("tip_detection");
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
        UpdateManualHints();
        ApplySkin();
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
            SelectTab(idx);
    }

    private void TodoGo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && int.TryParse(b.Tag?.ToString(), out int idx))
            SelectTab(idx);
    }

    private void SelectTab(int idx)
    {
        var navs = new[] { NavOverview, NavDevices, NavSecurity, NavInstall, NavAppearance, NavHelp };
        if (idx < 0 || idx >= navs.Length) return;
        Tabs.SelectedIndex = idx;
        for (int i = 0; i < navs.Length; i++) navs[i].IsDefault = i == idx;
        if (idx == 1) RefreshDevices();
        if (idx == 3) RefreshStatus(true);
    }

    private void QuickToggle_Click(object sender, RoutedEventArgs e)
    {
        App.Config.AutoUnlock = ChkAutoUnlock.IsChecked == true;
        App.Config.AutoLock = ChkAutoLock.IsChecked == true;
        App.Config.Save();
        App.Log.Info(L.Get("log_setting"));
        RefreshStatus(true);
    }

    private void ChkDetection_Click(object sender, RoutedEventArgs e)
    {
        bool paused = ChkDetection.IsChecked != true;
        App.Monitor.SetPaused(paused);
        RefreshStatus(true);
    }

    /// <summary>重点提示横幅的一键恢复：立即重新开启检测，无需再切到设置页找开关。</summary>
    private void BtnResumeDetection_Click(object sender, RoutedEventArgs e)
    {
        ChkDetection.IsChecked = true;
        App.Monitor.SetPaused(false);
        RefreshStatus(true);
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
            (Brush)FindResource("Border");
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
            SetStateBrush(CredStatus, "StateError");
            MessageBox.Show(err, L.Get("security_title"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        CredentialService.Save(TxtUser.Text, pwd, "");
        TxtPassword.Clear();
        TxtPasswordPlain.Clear();
        App.Log.Info("Windows 登录密码已验证并加密保存");
        CredStatus.Text = "✔ " + L.Get("cred_saved");
        SetStateBrush(CredStatus, "StateOk");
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
            try
            {
                InstallationService.RunElevated(arg);
                App.Log.Info("已请求管理员权限，请在弹出的窗口中完成确认");
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, L.Get("app_name"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        return false;
    }

    private void BtnInstallAll_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrElevate("--install")) return;
        var r = InstallationService.FullInstall();
        MessageBox.Show(r.Message, L.Get("install_title"), MessageBoxButton.OK,
            r.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
        App.Log.Info("安装/修复：" + r.Message.Replace("\n", " | "));
        RefreshStatus(true);
    }

    private void BtnUninstallAll_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(L.Get("msg_uninstall_all"), L.Get("app_name"),
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!InstallationService.IsAdmin())
        {
            if (!EnsureAdminOrElevate("--uninstall-full")) return;
            // 提权进程将完成彻底卸载并关闭本程序
            return;
        }
        var r = InstallationService.FullUninstall(false);
        App.Log.Info("彻底卸载：" + r.Message.Replace("\n", " | "));
        InstallationService.RunNsUninstaller();
        // 退出以释放安装目录占用，让卸载器删除所有程序文件
        Dispatcher.BeginInvoke(new Action(() =>
        {
            App.Monitor.Dispose();
            App.Tray?.Dispose();
            Application.Current.Shutdown();
        }), DispatcherPriority.ApplicationIdle);
    }

    private void RefreshAll()
    {
        if (!_uiReady) return;
        RefreshStatus(true);
        RefreshDevices();
        bool hasCred = CredentialService.HasCredential;
        CredStatus.Text = hasCred ? "✔ " + L.Get("cred_saved") : L.Get("cred_not_saved");
        SetStateBrush(CredStatus, hasCred ? "StateOk" : "StateWarn");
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
                var state = InstallationService.GetInstallState();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _cachedInstall = state;
                    _installCheckBusy = false;
                    if (_uiReady) RefreshStatus();
                }));
            });
        }
        var inst = _cachedInstall;
        bool cpOk = inst.CpRegistered;
        bool bgOk = inst.BackgroundActive;
        bool credOk = CredentialService.HasCredential;
        bool ready = cpOk && bgOk && credOk && authCount > 0;

        // 能力不可用时给出最高优先级重点提示：检测关闭=琥珀，电脑蓝牙未开启=红色
        bool radioOff = !App.Monitor.RadioAvailable;
        bool alert = paused || radioOff;
        PausedBanner.Visibility = alert ? Visibility.Visible : Visibility.Collapsed;
        if (alert)
        {
            BannerTitle.Text = radioOff ? L.Get("radio_banner_title") : L.Get("paused_banner_title");
            BannerText.Text = radioOff ? L.Get("radio_banner_text") : L.Get("paused_banner_text");
            // 蓝牙未开启不是软件开关能恢复的，隐藏「立即开启检测」避免误导用户
            BtnResumeDetection.Visibility = radioOff ? Visibility.Collapsed : Visibility.Visible;
        }
        string stateKey = radioOff ? "StateError"
            : paused ? "StateWarn"
            : !ready ? "StateError"
            : st == PresenceState.Present ? "StateOk" : "StateWarn";
        // 图标使用固定静态四色：绿=正常、蓝=检测中/信息、黄=检测关闭、红=异常/缺失
        string iconKey = radioOff ? "IconError"
            : paused ? "IconPaused"
            : !ready ? "IconError"
            : st == PresenceState.Present ? "IconOk" : "IconInfo";
        SetStateBrush(StatusDot, iconKey);
        SetStateBrush(StatusTitle, stateKey);
        // 同一状态卡片内按功能分层：状态标题随状态变色，详情为中性说明，授权设备数用紫色，就绪结论用绿/琥珀
        SetStateBrush(StatusDetail, radioOff ? "StateError" : paused ? "StateWarn"
            : st == PresenceState.Absent ? "StateMuted" : "StateInfo");
        StatusTitle.Text = radioOff ? L.Get("status_radio_off")
            : paused ? L.Get("status_paused_alert")
            : st == PresenceState.Present ? L.Get("status_present")
            : authCount == 0 ? L.Get("status_no_auth") : L.Get("status_absent");
        StatusDetail.Text = App.Monitor.Detail;
        StatusDevices.Text = L.Fmt("status_auth_count", authCount);
        StatusReady.Text = L.Fmt("status_ready", alert ? L.Get("ready_off")
            : ready ? L.Get("ready_yes") : L.Get("ready_no"));
        SetStateBrush(StatusDevices, authCount > 0 ? "StateAuth" : "StateWarn");
        SetStateBrush(StatusReady, alert ? (radioOff ? "StateError" : "StateWarn")
            : ready ? "StateOk" : "StateWarn");
        ChkDetection.IsChecked = !paused;

        // 识别耗时备注：检测中显示实时计时（蓝色提示），完成检测与识别置可解锁后立即显示本次 / 平均值
        var mon = App.Monitor;
        if (radioOff)
        {
            DetectNote.Text = L.Get("detect_note_radio_off");
            SetStateBrush(DetectNote, "StateError");
        }
        else if (paused)
        {
            DetectNote.Text = L.Get("detect_note_paused");
            SetStateBrush(DetectNote, "StateWarn");
        }
        else if (st != PresenceState.Present && authCount > 0)
        {
            DetectNote.Text = mon.LastDetectionSeconds >= 0
                ? L.Fmt("detect_note_live", mon.CurrentDetectionSeconds, mon.LastDetectionSeconds)
                : L.Fmt("detect_note_waiting", mon.CurrentDetectionSeconds);
            SetStateBrush(DetectNote, "StateInfo");
        }
        else if (mon.LastDetectionSeconds >= 0)
        {
            DetectNote.Text = L.Fmt("detect_note", mon.LastDetectionSeconds, mon.AverageDetectionSeconds);
            SetStateBrush(DetectNote, "StateMuted");
        }
        else
        {
            DetectNote.Text = L.Get("detect_note_none");
            SetStateBrush(DetectNote, "StateMuted");
        }

        var missing = new List<string>();
        if (!cpOk) missing.Add(L.Get("install_missing_item"));
        if (!bgOk) missing.Add(L.Get("install_missing_bg"));
        if (!credOk) missing.Add(L.Get("install_missing_cred"));
        if (authCount == 0) missing.Add(L.Get("install_missing_auth"));
        InstallSummary.Text = ready
            ? "✔ " + L.Get("install_summary_ok")
            : L.Fmt("install_summary_missing", missing.Count, string.Join("、", missing));
        SetStateBrush(InstallSummary, ready ? "StateOk" : "StateWarn");
        InstallDetected.Text = !inst.Installed
            ? L.Get("install_detect_none")
            : L.Fmt(inst.Incomplete ? "install_detect_incomplete" : "install_detect_ok", inst.Version);
        // 「安装检测结果」用蓝/琥珀/红，与上方「功能就绪结论」的绿/琥珀区分开
        SetStateBrush(InstallDetected, !inst.Installed ? "StateError"
            : inst.Incomplete ? "StateWarn" : "StateInfo");
        BtnInstallAll.Content = L.Get(!inst.Installed ? "btn_install_fresh"
            : inst.Incomplete ? "btn_install_repair" : "btn_install_reinstall");

        // 安装明细逐行按 ✔ / ✘ 上语义色，而不是整块同一颜色
        var installLines = new (string Key, string Value, bool Ok)[]
        {
            ("install_line_cp", cpOk ? "✔ " + L.Get("yes_done") : "✘ " + L.Get("no_done"), cpOk),
            ("install_line_bg", bgOk ? "✔ " + L.Get("yes_on") : "✘ " + L.Get("no_on"), bgOk),
            ("install_line_cred", credOk ? "✔ " + L.Get("yes_saved") : "✘ " + L.Get("no_saved"), credOk),
            ("install_line_auth", authCount > 0 ? $"✔ {authCount}" : "✘ " + L.Get("no_done"), authCount > 0)
        };
        InstallStatus.Inlines.Clear();
        for (int i = 0; i < installLines.Length; i++)
        {
            var line = installLines[i];
            var run = new Run(L.Fmt(line.Key, line.Value));
            run.SetResourceReference(Run.ForegroundProperty, line.Ok ? "StateOk" : "StateError");
            InstallStatus.Inlines.Add(run);
            if (i < installLines.Length - 1) InstallStatus.Inlines.Add(new LineBreak());
        }
        RefreshTodo(cpOk, bgOk, credOk, authCount, paused);
    }

    private string _lastTodoSig = "";

    /// <summary>当前状态页：列出实现完整锁屏 / 解锁功能还差哪些设置，可一键跳转到对应页面。</summary>
    private void RefreshTodo(bool cpOk, bool bgOk, bool credOk, int authCount, bool paused)
    {
        var c = App.Config;
        var rows = new (bool Done, string Key, int Tab)[]
        {
            (cpOk, "todo_cp", 3),
            (bgOk, "todo_bg", 3),
            (credOk, "todo_cred", 2),
            (authCount > 0, "todo_auth", 1),
            (c.AutoUnlock, "todo_unlock_switch", 0),
            (!paused, "todo_detection_switch", 0),
            (c.AutoLock, "todo_autolock_switch", 0)
        };
        var sig = L.Language + "#" + string.Concat(rows.Select(r => r.Done ? "1" : "0"));
        if (sig == _lastTodoSig) return;
        _lastTodoSig = sig;
        int left = rows.Count(r => !r.Done);
        TodoCount.Text = left == 0 ? "✔ " + L.Get("todo_done") : L.Fmt("todo_remaining", left);
        SetStateBrush(TodoCount, left == 0 ? "StateOk" : "StateWarn");
        var res = Application.Current.Resources;
        var doneBrush = res["StateOk"] as Brush ?? Brushes.Green;
        var todoBrush = res["StateWarn"] as Brush ?? Brushes.OrangeRed;
        var doneTextBrush = res["StateMuted"] as Brush ?? Brushes.SlateGray;
        var todoTextBrush = res["TextMain"] as Brush ?? Brushes.Black;
        TodoList.ItemsSource = rows.OrderBy(r => r.Done).Select(r => new TodoItem
        {
            Mark = r.Done ? "✔" : "○",
            MarkBrush = r.Done ? doneBrush : todoBrush,
            TextBrush = r.Done ? doneTextBrush : todoTextBrush,
            Text = L.Get(r.Key),
            GoText = L.Get("todo_go"),
            TabIndex = r.Tab,
            GoVisibility = r.Done ? Visibility.Collapsed : Visibility.Visible
        }).ToList();
        // 图片背景浮动模式下，新生成的清单文字也要加上自适应柔光，保证可读性
        if (_textHalo != null)
            Dispatcher.BeginInvoke(new Action(() => ApplyTextHalo(true, TodoList)));
    }

    private void RefreshDevices()
    {
        if (!_uiReady) return;
        var authDevices = App.Config.AuthorizedDevices.ToList();
        var authMacs = authDevices.Select(d => d.NormalizedMac).ToHashSet();
        bool onlyPhones = App.Config.OnlyShowPhonesAndWearables;
        // 修复：已授权设备仍显示在附近与已配对列表中，并标注「已授权」与 MAC，方便核对
        // 排序稳定（不随信号强度波动反复换位），消除列表跳动
        var list = App.Monitor.Devices
            .Where(d => !onlyPhones || d.IsPhoneOrWearable)
            .OrderByDescending(d => authMacs.Contains(d.NormalizedMacKey()))
            .ThenByDescending(d => d.Connected)
            .ThenByDescending(d => d.Paired)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(d => d.Mac, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 只有列表内容真正变化时才重建 ItemsSource，避免每秒触发 WPF 全表重绘
        var sig = string.Join("|", authDevices.Select(d => d.NormalizedMac)) + "#" +
                  (onlyPhones ? "1" : "0") + "#" +
                  string.Join("|", list.Select(d =>
                      $"{d.NormalizedMacKey()}:{d.Name}:{(d.Connected ? 1 : 0)}{(d.Paired ? 1 : 0)}:{d.TypeText}:{(authMacs.Contains(d.NormalizedMacKey()) ? 1 : 0)}"));
        if (sig == _lastDevicesSig) return;
        _lastDevicesSig = sig;

        AuthorizedList.ItemsSource = authDevices;
        EmptyAuthHint.Visibility = authDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        bool floating = App.Config.BackgroundMode == "image";
        var res = Application.Current.Resources;
        var badgeBg = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xF3, 0xE8, 0xFF));
        var unauthFg = res["StateMuted"] as Brush ?? Brushes.SlateGray;
        var okFg = res["StateAuth"] as Brush ?? Brushes.Purple;
        foreach (var d in list)
        {
            bool isAuth = authMacs.Contains(d.NormalizedMacKey());
            d.AuthMarkText = isAuth ? L.Get("btn_granted") : L.Get("mark_unauth");
            d.AuthBadgeBg = isAuth ? badgeBg : Brushes.Transparent;
            d.AuthMarkFg = isAuth ? okFg : unauthFg;
            d.CanGrant = !isAuth;
        }
        DiscoveredList.ItemsSource = list;
        // 图片模式下新生成的设备行也要补上自适应柔光，避免出现漏光的文字
        if (_textHalo != null)
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ApplyTextHalo(true, AuthorizedList);
                ApplyTextHalo(true, DiscoveredList);
            }));
    }
}

/// <summary>「完整功能设置清单」的单行数据，供 ItemsControl 绑定。</summary>
public sealed class TodoItem
{
    public string Mark { get; set; } = "";
    public Brush MarkBrush { get; set; } = Brushes.Gray;
    public Brush TextBrush { get; set; } = Brushes.Black;
    public string Text { get; set; } = "";
    public string GoText { get; set; } = "";
    public int TabIndex { get; set; }
    public Visibility GoVisibility { get; set; } = Visibility.Collapsed;
}
