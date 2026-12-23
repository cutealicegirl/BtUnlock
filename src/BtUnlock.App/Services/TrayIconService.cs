using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using BtUnlock.Models;

namespace BtUnlock.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly BluetoothMonitor _monitor;
    private readonly Action _showWindow;
    private readonly Action _exitApp;
    private readonly Logger _log;

    public TrayIconService(BluetoothMonitor monitor, Action showWindow, Action exitApp, Logger log)
    {
        _monitor = monitor;
        _showWindow = showWindow;
        _exitApp = exitApp;
        _log = log;

        _icon = new NotifyIcon
        {
            Text = "BtUnlock · 手机蓝牙解锁",
            Icon = LoadTrayIcon("tray-blue.ico"),
            Visible = true
        };
        _icon.DoubleClick += (_, _) => _showWindow();
        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 BtUnlock", null, (_, _) => _showWindow());
        menu.Items.Add("立即锁屏", null, (_, _) => { _log.Info("已手动锁屏"); BluetoothMonitor.LockWorkStation(); });
        var pause = new ToolStripMenuItem("暂停检测");
        pause.Click += (_, _) =>
        {
            pause.Checked = !pause.Checked;
            pause.Text = pause.Checked ? "恢复检测" : "暂停检测";
            _monitor.SetPaused(pause.Checked);
        };
        menu.Items.Add(pause);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => _exitApp());
        _icon.ContextMenuStrip = menu;

        _monitor.PresenceChanged += (state, _) =>
        {
            _icon.Icon = LoadTrayIcon(state == PresenceState.Present ? "tray-green.ico" : "tray-gray.ico");
            _icon.Text = state == PresenceState.Present
                ? "BtUnlock · 手机在附近，可以解锁"
                : "BtUnlock · 手机不在附近";
        };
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
                return new Icon(s);
            }
        }
        catch { }
        return SystemIcons.Application;
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
