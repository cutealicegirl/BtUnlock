using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Threading;
using BtUnlock.Core;
using BtUnlock.Models;

namespace BtUnlock.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _header;
    private readonly ToolStripMenuItem _open;
    private readonly ToolStripMenuItem _lockNow;
    private readonly ToolStripMenuItem _pause;
    private readonly ToolStripMenuItem _exit;
    private readonly BluetoothMonitor _monitor;
    private readonly Action _showWindow;
    private readonly Action _exitApp;
    private readonly Logger _log;
    // 图标颜色一律静态固定，不随主题或背景图片明暗变化；
    // 00 原生主题沿用经典四色整图标切换（蓝/绿/黄/红），娘化主题用当前头像 + 小号状态圆点
    private Icon _iconBlue, _iconGreen, _iconAmber, _iconRed;
    private string _avatarId;
    private readonly Image _imgOpen, _imgLock, _imgPause, _imgResume, _imgExit;
    private readonly Image _dotGreen, _dotBlue, _dotAmber, _dotRed;
    private StatusLevel _lastIconState = StatusLevel.Info;
    // 托盘图标此前只在 PresenceChanged / 打开菜单时刷新，授权设备、凭据、安装状态或离场预警变化时
    // 偶发滞留旧颜色；与桌面状态卡片同频 500ms 刷新（颜色未变则不重建图标，开销极低）。
    private readonly DispatcherTimer _syncTimer;

    // 与 App.xaml 的 IconOk / IconInfo / IconPaused / IconError 静态四色一一对应
    private static readonly Color StateBlue = Color.FromArgb(0x3B, 0x82, 0xF6);
    private static readonly Color StateGreen = Color.FromArgb(0x10, 0xB9, 0x81);
    private static readonly Color StateAmber = Color.FromArgb(0xF5, 0x9E, 0x0B);
    private static readonly Color StateRed = Color.FromArgb(0xEF, 0x44, 0x44);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public TrayIconService(BluetoothMonitor monitor, Action showWindow, Action exitApp, Logger log)
    {
        _monitor = monitor;
        _showWindow = showWindow;
        _exitApp = exitApp;
        _log = log;

        // 00 原生主题：直接采用既有四色整图标表示状态；娘化主题：当前头像 + 小号状态圆点。
        // 合成失败时退回内置静态挂锁图标，保证托盘图标永远不会空白
        _avatarId = AvatarIcons.Normalize(BtUnlock.App.Config.ThemeId);
        ModernMenuRenderer.HoverColor = ColorTranslator.FromHtml(AppThemes.Get(_avatarId).AccentSoft);
        BuildIconsFor(_avatarId, out _iconBlue, out _iconGreen, out _iconAmber, out _iconRed);
        _imgOpen = DrawMenuIcon(MenuIconKind.Window);
        _imgLock = DrawMenuIcon(MenuIconKind.Lock);
        _imgPause = DrawMenuIcon(MenuIconKind.Pause);
        _imgResume = DrawMenuIcon(MenuIconKind.Play);
        _imgExit = DrawMenuIcon(MenuIconKind.Power);
        // 与 App.xaml 的 IconOk / IconInfo / IconPaused / IconError 静态四色一一对应
        _dotGreen = DrawDot("#10B981");
        _dotBlue = DrawDot("#3B82F6");
        _dotAmber = DrawDot("#F59E0B");
        _dotRed = DrawDot("#EF4444");

        _icon = new NotifyIcon
        {
            Text = L.Get("app_name") + " · " + L.Get("app_subtitle"),
            Icon = _iconBlue,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => _showWindow();

        _menu = new ContextMenuStrip
        {
            Renderer = new ModernMenuRenderer(),
            Font = new Font("Microsoft YaHei UI", 9F),
            Padding = new Padding(4, 5, 4, 5),
            ShowImageMargin = true,
            ShowCheckMargin = false,
            ImageScalingSize = new Size(18, 18),
            // 收窄弹框：限制最大宽度，避免标题或长文案把菜单撑得很宽
            MaximumSize = new Size(190, 0),
            AutoClose = true,
            DropShadowEnabled = true
        };

        _header = new ToolStripMenuItem
        {
            Enabled = false,
            ImageScaling = ToolStripItemImageScaling.None,
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 3)
        };
        _menu.Items.Add(_header);

        _open = AddItem(_imgOpen, L.Get("tray_open"), () => _showWindow());
        _lockNow = AddItem(_imgLock, L.Get("btn_lock_now"), () =>
        {
            _log.Info(L.Get("log_locked"));
            SessionLocker.RequestInteractiveLock(_log);
        });
        _pause = AddItem(_imgPause, L.Get(App.Monitor.Paused ? "btn_resume" : "btn_pause"), () =>
        {
            bool next = !_monitor.Paused;
            _monitor.SetPaused(next);
            RefreshMenu();
        });
        _menu.Items.Add(new ToolStripSeparator { Margin = new Padding(4, 5, 4, 5) });
        _exit = AddItem(_imgExit, L.Get("tray_exit"), () => _exitApp());
        _icon.ContextMenuStrip = _menu;
        _menu.Opening += (_, _) => RefreshMenu();

        L.Changed += RefreshMenu;
        _monitor.PresenceChanged += (_, _) => RefreshMenu();
        _monitor.StatsChanged += RefreshMenu;
        _monitor.DevicesUpdated += RefreshMenu;
        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _syncTimer.Tick += (_, _) => RefreshMenu();
        _syncTimer.Start();
        RefreshMenu();
    }

    private ToolStripMenuItem AddItem(Image image, string text, Action onClick)
    {
        var item = new ToolStripMenuItem(text, image)
        {
            Padding = new Padding(4, 5, 6, 5),
            Margin = new Padding(0, 1, 0, 1)
        };
        item.Click += (_, _) => onClick();
        _menu.Items.Add(item);
        return item;
    }

    /// <summary>共享系统状态：与桌面状态卡片使用同一份就绪判定、优先级与文案口径。</summary>
    private StatusSnapshot ResolveStatus() =>
        SystemStatus.Resolve(_monitor, BtUnlock.App.Config.AuthorizedDevices.Count);

    private Icon IconFor(StatusLevel s) => s switch
    {
        StatusLevel.Ok => _iconGreen,
        StatusLevel.Paused => _iconAmber,
        StatusLevel.Error => _iconRed,
        _ => _iconBlue
    };

    private Image DotFor(StatusLevel s) => s switch
    {
        StatusLevel.Ok => _dotGreen,
        StatusLevel.Paused => _dotAmber,
        StatusLevel.Error => _dotRed,
        _ => _dotBlue
    };

    /// <summary>仅在状态分级真正变化时更换图标，避免频繁重建托盘图标导致闪烁。</summary>
    private void ApplyIconState(StatusLevel s)
    {
        if (s == _lastIconState) return;
        _lastIconState = s;
        _icon.Icon = IconFor(s);
    }

    /// <summary>外观设置切换主题后：按新主题重建四态托盘图标并立即应用当前状态。
    /// 只在主题真正变化时才重建，避免无谓的 GDI 句柄分配。</summary>
    public void RefreshAppearance()
    {
        var next = AvatarIcons.Normalize(BtUnlock.App.Config.ThemeId);
        if (next == _avatarId) return;
        BuildIconsFor(next, out var blue, out var green, out var amber, out var red);
        _avatarId = next;
        // 托盘菜单高亮色同步跟随当前主题
        ModernMenuRenderer.HoverColor = ColorTranslator.FromHtml(AppThemes.Get(next).AccentSoft);
        var old = new[] { _iconBlue, _iconGreen, _iconAmber, _iconRed };
        _iconBlue = blue;
        _iconGreen = green;
        _iconAmber = amber;
        _iconRed = red;
        var state = ResolveStatus().Level;
        _lastIconState = state;
        _icon.Icon = IconFor(state);
        foreach (var o in old)
        {
            try { o?.Dispose(); } catch { }
        }
    }

    /// <summary>按主题构建四态托盘图标：00 经典原生直接用静态四色整图标，娘化主题才合成头像 + 小圆点。</summary>
    private static void BuildIconsFor(string themeId, out Icon blue, out Icon green, out Icon amber, out Icon red)
    {
        if (themeId == AppThemes.NativeId)
        {
            blue = LoadTrayIcon("tray-blue.ico");
            green = LoadTrayIcon("tray-green.ico");
            amber = LoadTrayIcon("tray-amber.ico");
            red = LoadTrayIcon("tray-red.ico");
            return;
        }
        int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
        blue = BuildStateIcon(themeId, StateBlue, size) ?? LoadTrayIcon("tray-blue.ico");
        green = BuildStateIcon(themeId, StateGreen, size) ?? LoadTrayIcon("tray-green.ico");
        amber = BuildStateIcon(themeId, StateAmber, size) ?? LoadTrayIcon("tray-amber.ico");
        red = BuildStateIcon(themeId, StateRed, size) ?? LoadTrayIcon("tray-red.ico");
    }

    /// <summary>合成托盘图标：放大的人物头像 + 右下角小号静态状态色圆点（细白描边）。
    /// 以 4 倍超采样绘制后缩到系统小图标尺寸，保证浅色与深色任务栏上都清晰、人物主体突出。</summary>
    private static Icon? BuildStateIcon(string avatarId, Color stateColor, int size)
    {
        try
        {
            var png = AvatarIcons.LoadPngBytes(avatarId);
            if (png == null) return null;
            using var ms = new MemoryStream(png);
            using var src = new Bitmap(ms);
            const int scale = 4;
            int big = size * scale;
            using var canvas = new Bitmap(big, big, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(canvas))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                // 适度放大人物（1.12x 居中裁切），让小尺寸托盘里五官与项圈锁更清晰
                int zoom = (int)Math.Round(big * 1.12);
                int off = (zoom - big) / 2;
                g.DrawImage(src, new Rectangle(-off, -off, zoom, zoom));

                float dot = big * 0.26f;
                float pad = big * 0.03f;
                float x = big - dot - pad;
                float y = big - dot - pad;
                float ring = big * 0.028f;
                using var white = new SolidBrush(Color.White);
                g.FillEllipse(white, x - ring, y - ring, dot + ring * 2, dot + ring * 2);
                using var fill = new SolidBrush(stateColor);
                g.FillEllipse(fill, x, y, dot, dot);
            }
            using var small = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g2 = Graphics.FromImage(small))
            {
                g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g2.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g2.DrawImage(canvas, 0, 0, size, size);
            }
            IntPtr h = small.GetHicon();
            try
            {
                using var tmp = Icon.FromHandle(h);
                return (Icon)tmp.Clone();
            }
            finally { DestroyIcon(h); }
        }
        catch { return null; }
    }

    private static void SetText(ToolStripMenuItem item, string text)
    {
        if (item.Text != text) item.Text = text;
    }

    private void RefreshMenu()
    {
        bool paused = _monitor.Paused;
        var status = ResolveStatus();
        // 标题保持精简，状态用左侧圆点表示，避免长文本把托盘弹框撑宽；
        // 500ms 同频同步仅在内容真正变化时写入控件，避免无谓的托盘重绘。
        SetText(_header, L.Get("app_name") + " · v" + BtUnlock.App.Version);
        if (_header.ToolTipText != status.TrayText) _header.ToolTipText = status.TrayText;
        var dot = DotFor(status.Level);
        if (!ReferenceEquals(_header.Image, dot)) _header.Image = dot;
        SetText(_open, L.Get("tray_open"));
        SetText(_lockNow, L.Get("btn_lock_now"));
        SetText(_pause, L.Get(paused ? "btn_resume" : "btn_pause"));
        var pauseImg = paused ? _imgResume : _imgPause;
        if (!ReferenceEquals(_pause.Image, pauseImg)) _pause.Image = pauseImg;
        SetText(_exit, L.Get("tray_exit"));
        ApplyIconState(status.Level);
        UpdateTrayText(status);
    }

    private void UpdateTrayText(StatusSnapshot status)
    {
        string text = L.Get("app_name") + " · " + status.TrayText;
        if (_icon.Text != text) _icon.Text = text;
    }

    public void Notify(string title, string text)
    {
        try { _icon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info); } catch { }
    }

    private static Icon LoadTrayIcon(string fileName)
    {
        try
        {
            var sri = System.Windows.Application.GetResourceStream(
                new Uri($"pack://application:,,,/Assets/{fileName}"));
            if (sri != null)
            {
                using var s = sri.Stream;
                // 按当前 DPI 的系统小图标尺寸挑选最接近的一帧，避免 16x16 被拉伸成模糊 / 空白托盘图标
                try { return new Icon(s, SystemInformation.SmallIconSize); }
                catch
                {
                    s.Position = 0;
                    return new Icon(s);
                }
            }
        }
        catch { }
        return SystemIcons.Application;
    }

    private enum MenuIconKind { Window, Lock, Pause, Play, Power }

    private static Bitmap DrawMenuIcon(MenuIconKind kind)
    {
        var bmp = new Bitmap(40, 40, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(Color.FromArgb(51, 65, 85), 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var brush = new SolidBrush(Color.FromArgb(51, 65, 85));
        switch (kind)
        {
            case MenuIconKind.Window:
                g.DrawRectangle(pen, 6, 8, 28, 24);
                g.DrawLine(pen, 6, 15, 34, 15);
                using (var dot = new SolidBrush(ColorTranslator.FromHtml("#38BDF8")))
                    g.FillEllipse(dot, 11, 11, 3, 3);
                break;
            case MenuIconKind.Lock:
                g.DrawArc(pen, 13, 7, 14, 16, 180, 180);
                g.FillRectangle(brush, 10, 19, 20, 15);
                g.FillEllipse(System.Drawing.Brushes.White, 18.5f, 24, 3, 3);
                g.FillRectangle(System.Drawing.Brushes.White, 19.2f, 26, 1.6f, 5);
                break;
            case MenuIconKind.Pause:
                g.FillRectangle(brush, 12, 9, 5, 22);
                g.FillRectangle(brush, 23, 9, 5, 22);
                break;
            case MenuIconKind.Play:
                g.FillPolygon(brush, new[] { new PointF(13, 8), new PointF(32, 20), new PointF(13, 32) });
                break;
            case MenuIconKind.Power:
                g.DrawArc(pen, 11, 11, 18, 18, 225, 270);
                g.DrawLine(pen, 20, 6, 20, 20);
                break;
        }
        return bmp;
    }

    private static Bitmap DrawDot(string hex)
    {
        var color = ColorTranslator.FromHtml(hex);
        var bmp = new Bitmap(20, 20, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var b = new SolidBrush(color);
        g.FillEllipse(b, 3, 3, 14, 14);
        using var halo = new Pen(Color.FromArgb(48, color.R, color.G, color.B), 2f);
        g.DrawEllipse(halo, 1, 1, 18, 18);
        return bmp;
    }

    public void Dispose()
    {
        _syncTimer.Stop();
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _iconBlue.Dispose();
        _iconGreen.Dispose();
        _iconAmber.Dispose();
        _iconRed.Dispose();
        _imgOpen.Dispose();
        _imgLock.Dispose();
        _imgPause.Dispose();
        _imgResume.Dispose();
        _imgExit.Dispose();
        _dotGreen.Dispose();
        _dotBlue.Dispose();
        _dotAmber.Dispose();
        _dotRed.Dispose();
    }

    /// <summary>现代化托盘菜单渲染：白底、圆角高亮、细分隔线、柔和文字层级。</summary>
    private sealed class ModernMenuRenderer : ToolStripProfessionalRenderer
    {
        internal static Color HoverColor = Color.FromArgb(231, 248, 241);

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            e.Graphics.Clear(Color.White);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var pen = new Pen(Color.FromArgb(233, 237, 243));
            e.Graphics.DrawRectangle(pen, e.AffectedBounds.Left, e.AffectedBounds.Top,
                e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // 不绘制系统的灰色图标栏，图标与文字自然对齐
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (e.Item is ToolStripSeparator || !e.Item.Enabled)
            {
                e.Graphics.Clear(Color.White);
                return;
            }
            var g = e.Graphics;
            if (e.Item.Selected)
            {
                using var path = new GraphicsPath();
                int x = 5, y = 1, w = e.Item.Width - 10, h = e.Item.Height - 2, r = 6;
                path.AddArc(x, y, r * 2, r * 2, 180, 90);
                path.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
                path.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
                path.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
                path.CloseFigure();
                using var brush = new SolidBrush(HoverColor);
                g.FillPath(brush, path);
            }
            else
            {
                g.Clear(Color.White);
            }
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled
                ? Color.FromArgb(17, 24, 39)
                : Color.FromArgb(107, 114, 128);
            e.Graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var pen = new Pen(Color.FromArgb(233, 237, 243));
            e.Graphics.DrawLine(pen, 14, y, e.Item.Width - 14, y);
        }
    }
}
