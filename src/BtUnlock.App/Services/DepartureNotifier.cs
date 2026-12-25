using System.Windows.Forms;

namespace BtUnlock.Services;

/// <summary>
/// 桌面离场预警系统气泡（不依赖客户端窗口）。
/// SYSTEM 后台代理在检测到离场预警时，通过 WTS 在用户交互会话中拉起 BtUnlockAgent.exe --notify-departure &lt;lang&gt;，
/// 由该隐藏进程显示一次托盘气泡后自动退出；三语文案与「当前状态」离场提示一致。
/// </summary>
public static class DepartureNotifier
{
    public static void NotifyDesktop(string? language, Logger? log = null, bool recovered = false)
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "BtUnlockAgent.exe");
        if (!File.Exists(exe)) exe = Environment.ProcessPath ?? "";
        if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) return;
        var lang = language switch
        {
            "en" or "en-US" => "en",
            "ja" or "ja-JP" => "ja",
            _ => "zh"
        };
        string arg = recovered ? "--notify-recovered" : "--notify-departure";
        bool ok = SessionLocker.LaunchInUserSession(exe, $"{arg} {lang}", log);
        log?.Debug($"{(recovered ? "设备上线取消锁定" : "离场预警")}桌面气泡已投递：{ok}");
    }

    /// <summary>用户会话中的气泡子进程入口：显示一次系统托盘气泡后退出。</summary>
    public static int ShowBalloon(string? language, bool recovered = false)
    {
        try
        {
            L.SetLanguage(language);
            string title = L.Get("app_name");
            string text = L.Get(recovered ? "status_returned" : "status_departing");
            using var icon = new NotifyIcon
            {
                Icon = recovered ? SystemIcons.Information : SystemIcons.Warning,
                Visible = true,
                BalloonTipIcon = recovered ? ToolTipIcon.Info : ToolTipIcon.Warning,
                BalloonTipTitle = title,
                BalloonTipText = text
            };
            icon.ShowBalloonTip(2500);
            using var timer = new System.Windows.Forms.Timer { Interval = 3400 };
            timer.Tick += (_, _) => System.Windows.Forms.Application.ExitThread();
            timer.Start();
            System.Windows.Forms.Application.Run();
            return 0;
        }
        catch
        {
            return 1;
        }
    }
}
