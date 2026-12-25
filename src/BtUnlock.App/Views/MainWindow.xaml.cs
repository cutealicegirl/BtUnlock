using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using BtUnlock.Core;
using BtUnlock.Models;
using BtUnlock.Services;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using CheckBox = System.Windows.Controls.CheckBox;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using RadioButton = System.Windows.Controls.RadioButton;
using WpfPoint = System.Windows.Point;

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
    private readonly Dictionary<string, TextBlock> _themeLabels = new();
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
        BuildThemeChoices();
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
            // 启动时同步一次任务栏与快捷方式图标，确保与配置中的当前主题一致
            ThemeSync.RefreshAll(new WindowInteropHelper(this).Handle, App.Config.ThemeId);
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
        // 窗口不可见/最小化时 1 秒刷新（原 3 秒），配合 state.json 签名推送避免返回桌面看到旧耗时
        _timer.Interval = TimeSpan.FromSeconds(visible ? 0.5 : 1);
        if (visible) RefreshStatus(true);
    }

    private void LoadConfigToUi()
    {
        var c = App.Config;
        ChkAutoUnlock.IsChecked = c.AutoUnlock;
        ChkAutoLock.IsChecked = c.AutoLock;
        ChkDetection.IsChecked = !App.Monitor.Paused;
        ChkOnlyPhoneWearable.IsChecked = c.OnlyShowPhonesAndWearables;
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
        SyncBgModeCombo();
        CmbBgColor.Text = IsBgColorCustom ? c.BackgroundColor : AppThemes.Get(c.ThemeId).Bg;
        SelectThemeRadio(c.ThemeId);
        TxtBgImage.Text = EffectiveBgImageText();
        SldBgOpacity.Value = Math.Clamp(c.BackgroundOpacity, 0.1, 1.0);
        TxtBgOpacity.Text = $"{(int)(SldBgOpacity.Value * 100)}%";
        ApplyBackground();
        _loadingAppearance = false;
        ApplyAppIcon();
    }

    private void SyncBgModeCombo()
    {
        var mode = App.Config.BackgroundMode;
        foreach (ComboBoxItem item in CmbBgMode.Items)
            if (item.Tag?.ToString() == mode) CmbBgMode.SelectedItem = item;
        if (CmbBgMode.SelectedItem == null) CmbBgMode.SelectedIndex = 0;
        RowBgColor.Visibility = mode == "solid" ? Visibility.Visible : Visibility.Collapsed;
        RowBgImage.Visibility = mode == "solid" ? Visibility.Collapsed : Visibility.Visible;
        TxtBgImage.Text = EffectiveBgImageText();
    }

    private string EffectiveBgImageText() => App.Config.BackgroundMode switch
    {
        "theme" => L.Get("bg_theme_builtin") + " · " + AppThemes.DisplayName(App.Config.ThemeId),
        "image" => App.Config.BackgroundImagePath,
        _ => ""
    };

    /// <summary>当前是否处于「图片背景」显示模式（主题自带背景或用户自定义图片）。</summary>
    private bool HasFloatingBackground()
    {
        var c = App.Config;
        if (c.BackgroundMode == "theme")
            return AppThemes.IsMoe(c.ThemeId) && ThemeResources.BackgroundUri(c.ThemeId) != null;
        return c.BackgroundMode == "image" &&
               !string.IsNullOrWhiteSpace(c.BackgroundImagePath) &&
               File.Exists(c.BackgroundImagePath);
    }

    private void ApplyBackground()
    {
        var c = App.Config;
        Brush brush;
        var bgKey = c.BackgroundMode == "theme"
            ? "pack:" + AppThemes.Get(c.ThemeId).Id
            : c.BackgroundMode == "image" ? "file:" + c.BackgroundImagePath : "";
        if (HasFloatingBackground())
        {
            // 图片只加载一次并缓存；拖动透明度滑块时不再重复读取磁盘和解码大图
            if (_bgBitmap == null || !string.Equals(_bgBitmapPath, bgKey, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    BitmapImage? bi;
                    if (c.BackgroundMode == "theme")
                    {
                        bi = ThemeResources.LoadBackgroundBitmap(c.ThemeId);
                    }
                    else
                    {
                        bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.UriSource = new Uri(c.BackgroundImagePath, UriKind.Absolute);
                        bi.EndInit();
                        bi.Freeze();
                    }
                    _bgBitmap = bi;
                    _bgBitmapPath = bi != null ? bgKey : "";
                    _bgAnalysis = bi != null
                        ? AnalyzeBackground(bi)
                        : new BackgroundAnalysis(0.92, 1, 0, 0);
                }
                catch { _bgBitmap = null; _bgBitmapPath = ""; _bgAnalysis = new BackgroundAnalysis(0.92, 1, 0, 0); }
            }
            brush = _bgBitmap != null
                ? new ImageBrush(_bgBitmap) { Stretch = Stretch.UniformToFill }
                : new SolidColorBrush(Color.FromRgb(0xF4, 0xF6, 0xFA));
        }
        else
        {
            _bgBitmap = null;
            _bgBitmapPath = "";
            _bgAnalysis = new BackgroundAnalysis(0.92, 1, 0, 0);
            Color color;
            try
            {
                // 未在「界面外观」中手动指定过颜色时，页面底色跟随当前主题；
                // 一旦用户手动选过颜色，则始终尊重用户选择
                var hex = IsBgColorCustom ? c.BackgroundColor : AppThemes.Get(c.ThemeId).Bg;
                color = (Color)ColorConverter.ConvertFromString(hex);
            }
            catch { color = Color.FromRgb(0xF4, 0xF6, 0xFA); }
            brush = new SolidColorBrush(color);
        }
        brush.Opacity = Math.Clamp(c.BackgroundOpacity, 0.1, 1.0);
        BgLayer.Background = brush;
        TxtBgImage.Text = EffectiveBgImageText();
        ApplySkin();
    }

    /// <summary>未在「界面外观」中手动指定纯色背景时，页面底色跟随当前主题。</summary>
    private bool IsBgColorCustom =>
        App.Config.BackgroundColorCustom ||
        !string.Equals((App.Config.BackgroundColor ?? "").Trim(), "#F4F6FA", StringComparison.OrdinalIgnoreCase);

    /// <summary>解析主题色；用于图片背景模式的主题染色深墨与暗底。</summary>
    private static Color HexColor(string hex)
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return Color.FromRgb(0x24, 0x2B, 0x3A); }
    }

    /// <summary>把主题强调色按给定比例向白色提亮，用于深色图片背景上的柔和强调色，避免生硬纯黑与固定绿。</summary>
    private static Color Lighten(string hex, double ratio)
    {
        var c = HexColor(hex);
        byte Mix(byte v) => (byte)Math.Round(v + (255 - v) * ratio);
        return Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    private static SolidColorBrush HexBrush(string hex)
    {
        try
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }
        catch
        {
            var f = new SolidColorBrush(Colors.Gray);
            f.Freeze();
            return f;
        }
    }

    /// <summary>按背景不透明度混合到白色宿主，估算实际可见底色亮度（0~1）。</summary>
    private double EffectiveSolidLuminance()
    {
        var c = App.Config;
        var hex = IsBgColorCustom ? c.BackgroundColor : AppThemes.Get(c.ThemeId).Bg;
        var col = HexColor(hex ?? "#F4F6FA");
        double opacity = Math.Clamp(c.BackgroundOpacity, 0.1, 1.0);
        double lum = (0.2126 * col.R + 0.7152 * col.G + 0.0722 * col.B) / 255.0;
        return 1.0 - opacity * (1.0 - lum);
    }

    /// <summary>按比例向白色提亮颜色，用于暗色表面与柔和边框。</summary>
    private static Color Lighten(Color c, double ratio)
    {
        byte Mix(byte v) => (byte)Math.Round(v + (255 - v) * ratio);
        return Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    /// <summary>按比例向主题暗底压暗颜色，用于暗色表面的层次区分。</summary>
    private static Color Darken(Color c, double ratio)
    {
        byte Mix(byte v) => (byte)Math.Round(v * (1.0 - ratio));
        return Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    /// <summary>把当前主题的配色写入应用资源：强调色、卡片/侧栏/输入等表面色与次级按钮色。
    /// 警告、免责与状态语义色保持固定含义，不随主题漂移。</summary>
    private static void ApplyThemePalette(AppTheme t)
    {
        var res = Application.Current.Resources;
        res["Accent"] = HexBrush(t.Accent);
        res["AccentDark"] = HexBrush(t.AccentDark);
        res["AccentSoft"] = HexBrush(t.AccentSoft);
        res["AccentText"] = HexBrush(t.AccentText);
        res["Bg"] = HexBrush(t.Bg);
        res["Card"] = HexBrush(t.Card);
        res["Border"] = HexBrush(t.Border);
        res["TextMain"] = HexBrush(t.TextMain);
        res["TextSub"] = HexBrush(t.TextSub);
        res["CardBorderThickness"] = new Thickness(1);
        res["PopupBg"] = HexBrush(t.Card);
        res["NavHoverBg"] = HexBrush(t.NavHoverBg);
        res["SidebarBg"] = HexBrush(t.SidebarBg);
        res["SideChipBg"] = HexBrush(t.SideChipBg);
        res["SideText"] = HexBrush(t.SideText);
        res["SideTextSub"] = HexBrush(t.SideTextSub);
        res["SideTipSub"] = HexBrush(t.SideTipSub);
        res["SideTipAccent"] = HexBrush(t.SideTipAccent);
        res["ChipBg"] = HexBrush(t.ChipBg);
        res["RowBg"] = HexBrush(t.RowBg);
        res["InputBg"] = HexBrush(t.InputBg);
        res["TrackOff"] = HexBrush(t.TrackOff);
        res["SecondaryBg"] = HexBrush(t.SecondaryBg);
        res["SecondaryFg"] = HexBrush(t.SecondaryFg);
        res["SecondaryHover"] = HexBrush(t.SecondaryHover);
        // 语义色固定（与四色状态图标一致）：绿色=正常/在场、青=配对、紫=授权、琥珀=待完成/警告、红=错误、蓝=信息、灰=备注
        res["TypeBadgeBg"] = HexBrush("#E0F2FE");
        res["TypeBadgeFg"] = HexBrush("#0369A1");
        res["WarnBg"] = HexBrush("#FFFBEB");
        res["AlertBg"] = HexBrush("#FFFBEB");
        res["WarnBorder"] = HexBrush("#FDE68A");
        res["WarnFg"] = HexBrush("#B45309");
        res["WarnText"] = HexBrush("#92400E");
        res["DisclaimBg"] = HexBrush("#FEF2F2");
        res["DisclaimBorder"] = HexBrush("#FECACA");
        res["DisclaimFg"] = HexBrush("#B91C1C");
        res["DisclaimText"] = HexBrush("#991B1B");
        res["StateOk"] = HexBrush("#059669");
        res["StatePaired"] = HexBrush("#0891B2");
        res["StateAuth"] = HexBrush("#7C3AED");
        res["StateWarn"] = HexBrush("#B45309");
        res["StateError"] = HexBrush("#DC2626");
        res["StateInfo"] = HexBrush("#0369A1");
        res["StateMuted"] = HexBrush("#64748B");
        res["DangerBg"] = HexBrush("#FEF2F2");
        res["DangerBorder"] = HexBrush("#FECACA");
        res["DangerFg"] = HexBrush("#DC2626");
    }

    /// <summary>深色纯色背景下的高对比配色：只覆盖表面与文字色，强调色仍取自当前主题，
    /// 保证标题、侧栏菜单、下拉项与状态文字在暗底上清晰可读；浅色背景完全不进入此分支。</summary>
    private void ApplyDarkSolidPalette(AppTheme theme)
    {
        var res = Application.Current.Resources;
        var hex = IsBgColorCustom ? App.Config.BackgroundColor : theme.Bg;
        Color baseBg = HexColor(hex ?? "#1E293B");
        Color night = HexColor(theme.NightTint);
        Color surface = Lighten(Color.FromRgb(
            (byte)((baseBg.R * 7 + night.R * 3) / 10),
            (byte)((baseBg.G * 7 + night.G * 3) / 10),
            (byte)((baseBg.B * 7 + night.B * 3) / 10)), 0.06);
        Color accent = Lighten(theme.Accent, 0.44);
        Color softAccent = Color.FromArgb(0x38, HexColor(theme.Accent).R, HexColor(theme.Accent).G, HexColor(theme.Accent).B);

        res["Card"] = new SolidColorBrush(surface);
        res["SidebarBg"] = new SolidColorBrush(Darken(surface, 0.14));
        res["SideChipBg"] = new SolidColorBrush(Lighten(surface, 0.08));
        res["NavHoverBg"] = new SolidColorBrush(Lighten(surface, 0.14));
        res["ChipBg"] = new SolidColorBrush(Lighten(surface, 0.10));
        res["RowBg"] = new SolidColorBrush(Lighten(surface, 0.05));
        res["InputBg"] = new SolidColorBrush(Darken(surface, 0.10));
        res["Border"] = new SolidColorBrush(Lighten(surface, 0.20));
        res["TrackOff"] = new SolidColorBrush(Lighten(surface, 0.30));
        res["AccentSoft"] = new SolidColorBrush(softAccent);
        res["AccentText"] = new SolidColorBrush(accent);
        res["PopupBg"] = new SolidColorBrush(surface);
        res["TextMain"] = new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
        res["TextSub"] = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
        res["SideText"] = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
        res["SideTextSub"] = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
        res["SideTipSub"] = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
        res["SideTipAccent"] = new SolidColorBrush(accent);
        res["SecondaryBg"] = new SolidColorBrush(Lighten(surface, 0.14));
        res["SecondaryFg"] = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
        res["SecondaryHover"] = new SolidColorBrush(Lighten(surface, 0.22));

        res["TypeBadgeBg"] = new SolidColorBrush(Color.FromArgb(0x40, 0x38, 0xBD, 0xF8));
        res["TypeBadgeFg"] = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC));
        res["WarnBg"] = new SolidColorBrush(Color.FromArgb(0x36, 0xF5, 0x9E, 0x0B));
        res["AlertBg"] = new SolidColorBrush(Color.FromArgb(0x3C, 0xF5, 0x9E, 0x0B));
        res["WarnBorder"] = new SolidColorBrush(Color.FromArgb(0x70, 0xF5, 0x9E, 0x0B));
        res["WarnFg"] = new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D));
        res["WarnText"] = new SolidColorBrush(Color.FromRgb(0xFD, 0xE6, 0x8A));
        res["DisclaimBg"] = new SolidColorBrush(Color.FromArgb(0x36, 0xEF, 0x44, 0x44));
        res["DisclaimBorder"] = new SolidColorBrush(Color.FromArgb(0x70, 0xEF, 0x44, 0x44));
        res["DisclaimFg"] = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
        res["DisclaimText"] = new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA));
        res["DangerBg"] = new SolidColorBrush(Color.FromArgb(0x36, 0xEF, 0x44, 0x44));
        res["DangerBorder"] = new SolidColorBrush(Color.FromArgb(0x80, 0xEF, 0x44, 0x44));
        res["DangerFg"] = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));

        res["StateOk"] = new SolidColorBrush(Color.FromRgb(0x6E, 0xE7, 0xB7));
        res["StatePaired"] = new SolidColorBrush(Color.FromRgb(0x67, 0xE8, 0xF9));
        res["StateAuth"] = new SolidColorBrush(Color.FromRgb(0xC4, 0xB5, 0xFD));
        res["StateWarn"] = new SolidColorBrush(Color.FromRgb(0xFC, 0xD3, 0x4D));
        res["StateError"] = new SolidColorBrush(Color.FromRgb(0xFC, 0xA5, 0xA5));
        res["StateInfo"] = new SolidColorBrush(Color.FromRgb(0x93, 0xC5, 0xFD));
        res["StateMuted"] = new SolidColorBrush(Color.FromRgb(0xCB, 0xD5, 0xE1));
    }

    /// <summary>套用界面皮肤：纯色模式写入当前主题的全局配色与字体（主题切换即时生效）；
    /// 图片背景模式下去除全部分区框与底色、按图片明暗选择文字/柔光与遮罩，保证任意图片上都清晰可读。</summary>
    private void ApplySkin()
    {
        bool floating = HasFloatingBackground();
        var res = Application.Current.Resources;
        var theme = AppThemes.Get(App.Config.ThemeId);
        // 无论纯色还是图片背景，都先写入该主题的完整配色（强调色 / 次级按钮 / 开关等），
        // 避免图片模式下切换主题时按钮强调色仍停留在上一套主题
        ApplyThemePalette(theme);
        // 每个蓝牙娘主题带有自己的字体栈（如和风楷体、Q版幼圆），缺失字体时自动回退到微软雅黑
        var font = new FontFamily(theme.FontStack);
        if (!FontFamily.Equals(font)) FontFamily = font;

        if (!floating)
        {
            // 纯色模式：浅色背景沿用主题原配色；深色背景自动切到高对比暗色表面与浅色文字
            bool darkSolid = EffectiveSolidLuminance() < 0.45;
            if (darkSolid) ApplyDarkSolidPalette(theme);
            _darkText = !darkSolid;
            ContrastLayer.Background = Brushes.Transparent;
            _textHalo = null;
            ApplyTextHalo(false);
            _lastDevicesSig = "";
            _lastTodoSig = "";
            if (_uiReady)
            {
                RefreshStatus();
                RefreshDevices();
            }
            return;
        }

        // 亮图 → 主题染色深墨文字 + 白色柔光；暗图 → 高亮浅色文字 + 主题染色柔光与轻柔遮罩。
        // 深色承托层一律由当前主题的 NightTint 染色而来，不再使用生硬纯黑，
        // 让樱粉 / 夜紫 / 冰蓝 / 星蓝等暗底主题各自保有角色氛围且文字清晰。
        double lum = floating ? _bgAnalysis.Mean * 0.72 + _bgAnalysis.LightRatio * 0.28 : 0.92;
        _darkText = lum >= 0.52;
        Color dayInk = HexColor(theme.DayInk);
        Color nightTint = HexColor(theme.NightTint);
        Color main = _darkText ? dayInk : Color.FromRgb(0xFA, 0xF8, 0xFE);
        Color sub = _darkText ? Lighten(theme.DayInk, 0.36) : Color.FromRgb(0xE2, 0xDF, 0xEE);
        Color accent = _darkText ? HexColor(theme.AccentText) : Lighten(theme.Accent, 0.46);
        Color warn = _darkText ? Color.FromRgb(0x8A, 0x2B, 0x0B) : Color.FromRgb(0xFF, 0xE0, 0x9B);
        Color danger = _darkText ? Color.FromRgb(0x8F, 0x14, 0x14) : Color.FromRgb(0xFF, 0xCD, 0xCD);
        // 图片背景上的极轻承托层：不画分区边框，只给文字区域柔和的主题同向半透明底色
        Color veil = _darkText ? Lighten(theme.Bg, 0.52) : nightTint;
        SolidColorBrush Surface(byte a) => new(Color.FromArgb(a, veil.R, veil.G, veil.B));
        Color softChip = _darkText ? Color.FromRgb(0xFF, 0xFF, 0xFF) : Lighten(theme.NightTint, 0.24);

        res["Card"] = Surface(_darkText ? (byte)0x82 : (byte)0x94);
        res["Border"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xE9, 0xED, 0xF3));
        res["TextMain"] = new SolidColorBrush(floating ? main : HexColor(theme.TextMain));
        res["TextSub"] = new SolidColorBrush(floating ? sub : HexColor(theme.TextSub));
        res["CardBorderThickness"] = floating ? new Thickness(0) : new Thickness(1);
        // 强调底色与文字全部跟随当前主题，不再是固定的绿色
        res["AccentSoft"] = floating
            ? (_darkText
                ? new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0x66, softChip.R, softChip.G, softChip.B)))
            : HexBrush(theme.AccentSoft);
        res["AccentText"] = new SolidColorBrush(accent);
        // 下拉项不在主窗口对比层之下，需要自带随明暗切换的主题染色不透明底色保证可读
        res["PopupBg"] = floating
            ? (_darkText
                ? new SolidColorBrush(Color.FromArgb(0xF6, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0xF3, nightTint.R, nightTint.G, nightTint.B)))
            : HexBrush(theme.Card);
        res["NavHoverBg"] = floating ? Surface(_darkText ? (byte)0x50 : (byte)0x60) : HexBrush(theme.NavHoverBg);
        res["SidebarBg"] = floating ? Surface(_darkText ? (byte)0xA4 : (byte)0xB4) : HexBrush(theme.SidebarBg);
        res["SideChipBg"] = floating ? Surface(_darkText ? (byte)0x60 : (byte)0x72) : HexBrush(theme.SideChipBg);
        res["SideText"] = new SolidColorBrush(floating ? main : HexColor(theme.SideText));
        res["SideTextSub"] = new SolidColorBrush(floating ? sub : HexColor(theme.SideTextSub));
        res["SideTipSub"] = new SolidColorBrush(floating ? sub : HexColor(theme.SideTipSub));
        res["SideTipAccent"] = new SolidColorBrush(accent);
        res["ChipBg"] = floating ? Surface(_darkText ? (byte)0x50 : (byte)0x60) : HexBrush(theme.ChipBg);
        res["RowBg"] = floating ? Surface(_darkText ? (byte)0x44 : (byte)0x56) : HexBrush(theme.RowBg);
        res["TypeBadgeBg"] = floating ? Surface(_darkText ? (byte)0x50 : (byte)0x60) : new SolidColorBrush(Color.FromRgb(0xE0, 0xF2, 0xFE));
        res["TypeBadgeFg"] = new SolidColorBrush(floating ? main : Color.FromRgb(0x03, 0x69, 0xA1));
        res["WarnBg"] = floating ? Surface(_darkText ? (byte)0x50 : (byte)0x60) : new SolidColorBrush(Color.FromRgb(0xFF, 0xFB, 0xEB));
        // 重点提示横幅在图片背景上也保留琥珀底色，避免无底色的警示块不够醒目
        res["AlertBg"] = floating
            ? (_darkText
                ? new SolidColorBrush(Color.FromArgb(0xEA, 0xFF, 0xFB, 0xEB))
                : new SolidColorBrush(Color.FromArgb(0xF0, 0x3A, 0x26, 0x0A)))
            : new SolidColorBrush(Color.FromRgb(0xFF, 0xFB, 0xEB));
        res["WarnBorder"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xFD, 0xE6, 0x8A));
        res["WarnFg"] = new SolidColorBrush(floating ? warn : Color.FromRgb(0xB4, 0x53, 0x09));
        res["WarnText"] = new SolidColorBrush(floating ? main : Color.FromRgb(0x92, 0x40, 0x0E));
        res["DisclaimBg"] = floating ? Surface(_darkText ? (byte)0x50 : (byte)0x60) : new SolidColorBrush(Color.FromRgb(0xFE, 0xF2, 0xF2));
        res["DisclaimBorder"] = floating ? Brushes.Transparent : new SolidColorBrush(Color.FromRgb(0xFE, 0xCA, 0xCA));
        res["DisclaimFg"] = new SolidColorBrush(floating ? danger : Color.FromRgb(0xB9, 0x1C, 0x1C));
        res["DisclaimText"] = new SolidColorBrush(floating ? main : Color.FromRgb(0x99, 0x1B, 0x1B));
        res["InputBg"] = floating ? Surface(_darkText ? (byte)0xBA : (byte)0xC4) : HexBrush(theme.InputBg);
        res["TrackOff"] = floating
            ? new SolidColorBrush(_darkText ? Lighten(theme.Bg, 0.15) : Lighten(theme.NightTint, 0.55))
            : HexBrush(theme.TrackOff);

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
            ? (_darkText ? Lighten(theme.DayInk, 0.28) : Color.FromRgb(0xD2, 0xCF, 0xE2))
            : Color.FromRgb(0x64, 0x74, 0x8B));

        // 方向性对比遮罩：主界面文字集中在左侧与中部，右侧多用于展示角色；
        // 左强右弱的渐变柔层压住复杂背景纹理，同时保留插画右侧人物完整清晰。
        // 深色 / 浅色 / 明暗混杂图片按亮度分析自动调整遮罩浓度与文字柔光。
        double mid = floating ? Math.Clamp(1.0 - Math.Abs(lum - 0.5) / 0.5, 0, 1) : 0;
        double risk = floating ? _bgAnalysis.ContrastRisk : 0;
        if (floating)
        {
            // 降低遮罩整体浓度并用主题染色替代纯黑，避免暗底插画被压成一片黑；
            // 文字清晰度由左强右弱遮罩 + 半透明承托层 + 主题染色柔光共同保证
            double strength = _darkText
                ? 0.06 + 0.14 * mid + 0.10 * risk
                : 0.16 + 0.10 * mid + 0.10 * risk;
            byte leftA = (byte)Math.Round(255 * Math.Clamp(strength + (_darkText ? 0.26 : 0.22), 0.20, 0.58));
            byte midA = (byte)Math.Round(255 * Math.Clamp(strength + (_darkText ? 0.10 : 0.08), 0.12, 0.40));
            byte rightA = (byte)Math.Round(255 * Math.Clamp(strength * 0.25, 0.02, 0.14));
            Color wash = _darkText ? Lighten(theme.Bg, 0.55) : HexColor(theme.NightTint);
            ContrastLayer.Background = new LinearGradientBrush
            {
                StartPoint = new WpfPoint(0, 0),
                EndPoint = new WpfPoint(1, 0),
                GradientStops = new GradientStopCollection
                {
                    new(Color.FromArgb(leftA, wash.R, wash.G, wash.B), 0.0),
                    new(Color.FromArgb(midA, wash.R, wash.G, wash.B), 0.55),
                    new(Color.FromArgb(rightA, wash.R, wash.G, wash.B), 1.0)
                }
            };
            // 文字清晰度优先：原生主题（无自带插画背景）完全不加文字阴影；
            // 萌娘主题只保留极轻的同向柔光，主要靠方向性遮罩与半透明承托层保证对比度，
            // 避免过重描边让中文笔画糊在一起
            if (theme.Id != AppThemes.NativeId)
            {
                Color halo = _darkText
                    ? Color.FromArgb(0xD0, 0xFF, 0xFF, 0xFF)
                    : Color.FromArgb(0xC0, nightTint.R, nightTint.G, nightTint.B);
                _textHalo = new DropShadowEffect
                {
                    Color = halo,
                    BlurRadius = (_darkText ? 1.2 : 1.6) + 0.5 * mid + 0.4 * risk,
                    ShadowDepth = 0,
                    Opacity = Math.Min(0.45, (_darkText ? 0.28 : 0.34) + 0.04 * Math.Max(mid, risk)),
                    RenderingBias = RenderingBias.Quality
                };
                _textHalo.Freeze();
            }
            else
            {
                _textHalo = null;
            }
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
        bool on = floating ?? HasFloatingBackground();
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
        UpdateThemeLabels();
        Title = L.Get("app_name") + " · " + L.Get("app_subtitle") + " · v" + App.Version;
        if (CmbBgMode.Items.Count >= 3)
        {
            ((ComboBoxItem)CmbBgMode.Items[0]).Content = L.Get("bg_solid");
            ((ComboBoxItem)CmbBgMode.Items[1]).Content = L.Get("bg_theme");
            ((ComboBoxItem)CmbBgMode.Items[2]).Content = L.Get("bg_image");
        }
        TxtBgImage.Text = EffectiveBgImageText();
        ChkDetection.ToolTip = L.Get("tip_detection");
        BtnLockNow.ToolTip = L.Get("tip_lock");
        BtnRescan.ToolTip = L.Get("tip_rescan");
        ChkAutoUnlock.ToolTip = L.Get("tip_auto_unlock");
        ChkAutoLock.ToolTip = L.Get("tip_auto_lock");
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

    /// <summary>外观设置的蓝牙娘主题卡片：头像 + 配色点（主色 / 页面底色 / 文字色）+ 主题名称。</summary>
    private void BuildThemeChoices()
    {
        if (Application.Current.Resources["ThemeChoice"] is not Style style) return;
        foreach (var t in AppThemes.All)
        {
            var stack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };

            var img = new Image
            {
                Source = AvatarIcons.LoadBitmap(t.Id),
                Width = 54,
                Height = 54,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            stack.Children.Add(img);

            var dots = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0)
            };
            dots.Children.Add(ColorDot(t.Accent));
            dots.Children.Add(ColorDot(t.Bg, t.Border));
            dots.Children.Add(ColorDot(t.TextMain));
            stack.Children.Add(dots);

            var nameLabel = new TextBlock
            {
                Text = L.Get(t.CharacterKey),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            nameLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextMain");
            stack.Children.Add(nameLabel);
            _themeLabels[t.Id] = nameLabel;

            var styleLabel = new TextBlock
            {
                Text = L.Get("theme_" + t.Id),
                Uid = "theme_" + t.Id,
                FontSize = 9.5,
                Margin = new Thickness(0, 1, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            styleLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSub");
            stack.Children.Add(styleLabel);

            var rb = new RadioButton
            {
                GroupName = "Themes",
                Style = style,
                Tag = t.Id,
                Content = stack,
                Uid = "theme_" + t.Id,
                ToolTip = L.Get(t.CharacterKey) + " · " + L.Get("theme_" + t.Id)
            };
            rb.Checked += Theme_Checked;
            ThemeChoices.Children.Add(rb);
        }
    }

    private static Ellipse ColorDot(string fill, string? stroke = null)
    {
        return new Ellipse
        {
            Width = 9,
            Height = 9,
            Margin = new Thickness(0, 0, 3, 0),
            Fill = HexBrush(fill),
            Stroke = stroke != null ? HexBrush(stroke) : null,
            StrokeThickness = stroke != null ? 1 : 0
        };
    }

    private void UpdateThemeLabels()
    {
        foreach (var rb in ThemeChoices.Children.OfType<RadioButton>())
        {
            var id = rb.Tag as string ?? "";
            rb.ToolTip = L.Get(AppThemes.Get(id).CharacterKey) + " · " + L.Get("theme_" + id);
        }
        foreach (var kv in _themeLabels)
            kv.Value.Text = L.Get(AppThemes.Get(kv.Key).CharacterKey);
        foreach (var st in LogicalDescendants<TextBlock>(ThemeChoices))
        {
            if (st.FontSize < 10 && !string.IsNullOrEmpty(st.Text))
            {
                // 主题风格名（小字）随语言刷新
                var id = st.Uid;
                if (!string.IsNullOrEmpty(id) && id.StartsWith("theme_"))
                    st.Text = L.Get(id);
            }
        }
    }

    /// <summary>同步主题卡片的选中状态（不触发切换逻辑）。</summary>
    private void SelectThemeRadio(string? id)
    {
        var key = AppThemes.Get(id).Id;
        foreach (var rb in ThemeChoices.Children.OfType<RadioButton>())
        {
            if (string.Equals(rb.Tag as string, key, StringComparison.Ordinal))
            {
                if (rb.IsChecked != true) rb.IsChecked = true;
                break;
            }
        }
    }

    /// <summary>外观设置切换主题：保存选择，并立即切换配色、字体、页面底色与全部图标。</summary>
    private void Theme_Checked(object sender, RoutedEventArgs e)
    {
        if (!_uiReady || _loadingAppearance) return;
        if (sender is not RadioButton rb || rb.Tag is not string raw) return;
        var id = AppThemes.Get(raw).Id;
        if (id == AppThemes.Get(App.Config.ThemeId).Id) return;
        App.Config.ThemeId = id;
        // 未显式选择自定义图片时，娘化主题自动切到自带全身插画背景；原生主题回到纯色
        if (App.Config.BackgroundMode != "image")
            App.Config.BackgroundMode = AppThemes.IsMoe(id) ? "theme" : "solid";
        try { App.Config.Save(); } catch { }
        ApplyTheme();
        App.Log.Info(L.Fmt("log_theme_changed", AppThemes.DisplayName(id)));
    }

    /// <summary>应用主题：背景（ThemeResources）/ 配色与字体（ApplySkin）/ 全部图标（窗口、任务栏、快捷方式、托盘）。</summary>
    private void ApplyTheme()
    {
        // 未手动指定背景色时，让取色框显示当前主题底色，避免与实际页面底色不一致
        if (!IsBgColorCustom)
        {
            _loadingAppearance = true;
            try { CmbBgColor.Text = AppThemes.Get(App.Config.ThemeId).Bg; } catch { }
            _loadingAppearance = false;
        }
        SyncBgModeCombo();
        ApplyBackground();
        ApplyAppIcon();
        ThemeSync.RefreshAll(new WindowInteropHelper(this).Handle, App.Config.ThemeId);
    }

    /// <summary>按当前主题编号刷新窗口 / 任务栏图标、侧栏品牌头像与托盘图标。</summary>
    private void ApplyAppIcon()
    {
        try
        {
            var bmp = ThemeResources.LoadAvatarBitmap(App.Config.ThemeId);
            Icon = bmp;
            ImgLogo.Source = bmp;
            ThemeSync.RefreshWindowIcon(new WindowInteropHelper(this).Handle, App.Config.ThemeId);
        }
        catch { }
        App.Tray?.RefreshAppearance();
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
        var mode = item.Tag?.ToString() ?? "solid";
        if (mode == "theme" && !AppThemes.IsMoe(App.Config.ThemeId))
        {
            // 原生主题没有角色插画，选择主题背景时自动切回纯色
            mode = "solid";
            SyncBgModeCombo();
        }
        App.Config.BackgroundMode = mode;
        RowBgColor.Visibility = mode == "solid" ? Visibility.Visible : Visibility.Collapsed;
        RowBgImage.Visibility = mode == "solid" ? Visibility.Collapsed : Visibility.Visible;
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
        App.Config.BackgroundColorCustom = true;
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
        SyncBgModeCombo();
        ApplyBackground();
        App.Config.Save();
        App.Log.Info(L.Get("log_bg_changed"));
    }

    private void BtnClearImage_Click(object sender, RoutedEventArgs e)
    {
        App.Config.BackgroundImagePath = "";
        App.Config.BackgroundMode = "solid";
        SyncBgModeCombo();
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
        try
        {
            CredentialService.Save(TxtUser.Text, pwd, "");
        }
        catch (UnauthorizedAccessException ex)
        {
            TxtPassword.Clear();
            TxtPasswordPlain.Clear();
            App.Log.Error("保存登录密码被拒绝：" + ex.Message);
            CredStatus.Text = "✘ " + L.Get("msg_acl_save_failed");
            SetStateBrush(CredStatus, "StateError");
            MessageBox.Show(L.Get("msg_acl_save_failed"), L.Get("security_title"),
                MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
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
        bool reconnecting = App.Monitor.UiReconnecting;
        bool departing = App.Monitor.UiDepartureWarning;
        // 自动解锁尚未就绪（还需完成具体设置）时按红色警示显示，与「还需完成具体的设置才可解锁」文案一致
        string stateKey = radioOff ? "StateError"
            : paused ? "StateWarn"
            : !ready ? "StateError"
            : departing ? "StateWarn"
            : reconnecting ? "StateInfo"
            : st == PresenceState.Present ? "StateOk" : "StateWarn";
        // 图标使用固定静态四色：绿=正常、蓝=检测中/信息、黄=检测关闭、红=异常/未就绪
        string iconKey = radioOff ? "IconError"
            : paused ? "IconPaused"
            : !ready ? "IconError"
            : departing ? "IconInfo"
            : reconnecting ? "IconInfo"
            : st == PresenceState.Present ? "IconOk" : "IconInfo";
        SetStateBrush(StatusDot, iconKey);
        SetStateBrush(StatusTitle, stateKey);
        // 同一状态卡片内按功能分层：主标题与圆点同色，详情为中性说明，授权设备数用紫色，就绪结论用绿/琥珀
        SetStateBrush(StatusDetail, radioOff ? "StateError" : paused || departing ? "StateWarn"
            : "StateMuted");
        // 提示文字随具体条件动态变化：列出真正缺失的设置项，不套用笼统文案
        var setupMissing = new List<string>();
        if (radioOff) setupMissing.Add(L.Get("todo_radio"));
        if (paused) setupMissing.Add(L.Get("todo_detection_switch"));
        if (!credOk) setupMissing.Add(L.Get("todo_cred"));
        if (!cpOk) setupMissing.Add(L.Get("todo_cp"));
        if (!bgOk) setupMissing.Add(L.Get("todo_bg"));
        if (authCount == 0) setupMissing.Add(L.Get("todo_auth"));
        if (!App.Config.AutoUnlock) setupMissing.Add(L.Get("todo_unlock_switch"));
        string readyHint = setupMissing.Count == 0 ? L.Get("ready_yes")
            : setupMissing.Count == 1 ? L.Fmt("ready_setup_one", setupMissing[0])
            : L.Fmt("ready_setup_many", setupMissing.Count);

        StatusTitle.Text = radioOff ? L.Get("status_radio_off")
            : paused ? L.Get("status_paused_alert")
            : departing ? L.Get("status_departing")
            : reconnecting ? L.Get("status_reconnecting")
            : st == PresenceState.Present
                ? (!ready ? L.Get("status_present_not_ready") : L.Get("status_present"))
            : authCount == 0 ? L.Get("status_no_auth") : L.Get("status_absent");
        // 在场且已就绪时主标题「设备在附近，已解锁」已完整表达状态，
        // 不再显示重复的「设备已靠近，可以解锁：蓝牙锁」小字；仅在其他需要补充说明的场景中展示详情。
        string detail = !ready && !radioOff && !paused ? readyHint : App.Monitor.Detail;
        if (st == PresenceState.Present && ready) detail = "";
        if (detail == StatusTitle.Text) detail = "";
        StatusDetail.Text = detail;
        StatusDetail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        StatusDevices.Text = L.Fmt("status_auth_count", authCount);
        StatusReady.Text = L.Fmt("status_ready", readyHint);
        SetStateBrush(StatusDevices, authCount > 0 ? "StateAuth" : "StateWarn");
        SetStateBrush(StatusReady, alert ? (radioOff ? "StateError" : "StateWarn")
            : ready ? "StateOk" : "StateWarn");
        ChkDetection.IsChecked = !paused;

        // 识别耗时固定分为「上次」与「平均」两项：计时与样本统一来自后台代理写入的 state.json，
        // 客户端只读展示，绝不用本地扫描状态/本地时钟拼接，避免两套口径造成不更新或数值错误。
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
        bool floating = HasFloatingBackground();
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
