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
            Text = L.Get("app_name") + " · " + L.Get("app_subtitle"),
            Icon = LoadTrayIcon("tray-blue.ico"),
            Visible = true
        };
        _icon.DoubleClick += (_, _) => _showWindow();
        var menu = new ContextMenuStrip();
        var open = menu.Items.Add(L.Get("tray_open"), null, (_, _) => _showWindow());
        var lockNow = menu.Items.Add(L.Get("btn_lock_now"), null, (_, _) =>
        {
            _log.Info(L.Get("log_locked"));
            BluetoothMonitor.LockWorkStation();
        });
        var pause = new ToolStripMenuItem(L.Get("btn_pause"));
        pause.Click += (_, _) =>
        {
            pause.Checked = !pause.Checked;
            pause.Text = L.Get(pause.Checked ? "btn_resume" : "btn_pause");
            _monitor.SetPaused(pause.Checked);
        };
        menu.Items.Add(pause);
        menu.Items.Add(new ToolStripSeparator());
        var exit = menu.Items.Add(L.Get("tray_exit"), null, (_, _) => _exitApp());
        _icon.ContextMenuStrip = menu;

        L.Changed += () =>
        {
            open.Text = L.Get("tray_open");
            lockNow.Text = L.Get("btn_lock_now");
            pause.Text = L.Get(pause.Checked ? "btn_resume" : "btn_pause");
            exit.Text = L.Get("tray_exit");
            UpdateTrayText(_monitor.State);
        };

        _monitor.PresenceChanged += (state, _) =>
        {
            _icon.Icon = LoadTrayIcon(state == PresenceState.Present ? "tray-green.ico" : "tray-gray.ico");
            UpdateTrayText(state);
        };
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
