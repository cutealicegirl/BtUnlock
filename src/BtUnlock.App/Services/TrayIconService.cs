using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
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
    private readonly Icon _iconBlue, _iconGreen, _iconGray;
    private readonly Image _imgOpen, _imgLock, _imgPause, _imgResume, _imgExit;
    private readonly Image _dotGreen, _dotOrange, _dotGray;
    private PresenceState _lastState = PresenceState.Unknown;

    public TrayIconService(BluetoothMonitor monitor, Action showWindow, Action exitApp, Logger log)
    {
        _monitor = monitor;
        _showWindow = showWindow;
        _exitApp = exitApp;
        _log = log;

        // 图标只加载一次并缓存，避免状态切换时反复创建 GDI 句柄
        _iconBlue = LoadTrayIcon("tray-blue.ico");
        _iconGreen = LoadTrayIcon("tray-green.ico");
        _iconGray = LoadTrayIcon("tray-gray.ico");
        _imgOpen = DrawMenuIcon(MenuIconKind.Window);
        _imgLock = DrawMenuIcon(MenuIconKind.Lock);
        _imgPause = DrawMenuIcon(MenuIconKind.Pause);
        _imgResume = DrawMenuIcon(MenuIconKind.Play);
        _imgExit = DrawMenuIcon(MenuIconKind.Power);
        _dotGreen = DrawDot("#10B981");
        _dotOrange = DrawDot("#F97316");
        _dotGray = DrawDot("#94A3B8");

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

        L.Changed += () =>
        {
            RefreshMenu();
            UpdateTrayText(_monitor.State);
        };
        _monitor.PresenceChanged += (state, _) =>
        {
            if (state != _lastState)
            {
                _icon.Icon = state == PresenceState.Present ? _iconGreen : _iconGray;
                _lastState = state;
            }
            UpdateTrayText(state);
            RefreshMenu();
        };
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

    private void RefreshMenu()
    {
        bool paused = _monitor.Paused;
        bool present = _monitor.State == PresenceState.Present;
        // 标题保持精简，状态用左侧圆点表示，避免长文本把托盘弹框撑宽
        _header.Text = L.Get("app_name") + " · v" + BtUnlock.App.Version;
        _header.ToolTipText = paused ? L.Get("status_paused") : present ? L.Get("status_present") : L.Get("status_absent");
        _header.Image = paused ? _dotGray : present ? _dotGreen : _dotOrange;
        _open.Text = L.Get("tray_open");
        _lockNow.Text = L.Get("btn_lock_now");
        _pause.Text = L.Get(paused ? "btn_resume" : "btn_pause");
        _pause.Image = paused ? _imgResume : _imgPause;
        _exit.Text = L.Get("tray_exit");
        _icon.Text = L.Get("app_name") + " · " + (paused ? L.Get("status_paused")
            : present ? L.Get("status_present") : L.Get("status_absent"));
    }

    private void UpdateTrayText(PresenceState state)
    {
        _icon.Text = L.Get("app_name") + " · " + (state == PresenceState.Present
            ? L.Get("status_present") : L.Get("status_absent"));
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
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _iconBlue.Dispose();
        _iconGreen.Dispose();
        _iconGray.Dispose();
        _imgOpen.Dispose();
        _imgLock.Dispose();
        _imgPause.Dispose();
        _imgResume.Dispose();
        _imgExit.Dispose();
        _dotGreen.Dispose();
        _dotOrange.Dispose();
        _dotGray.Dispose();
    }

    /// <summary>现代化托盘菜单渲染：白底、圆角高亮、细分隔线、柔和文字层级。</summary>
    private sealed class ModernMenuRenderer : ToolStripProfessionalRenderer
    {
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
                using var brush = new SolidBrush(Color.FromArgb(231, 248, 241));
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
