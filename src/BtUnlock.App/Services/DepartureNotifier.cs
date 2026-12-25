using System.Windows.Forms;

namespace BtUnlock.Services;

/// <summary>
/// 桌面离场预警 / 取消锁定系统气泡（不依赖客户端窗口）。
/// SYSTEM 后台代理在检测到离场预警时，通过 WTS 在用户交互会话中拉起 BtUnlockAgent.exe --notify-departure &lt;lang&gt;，
/// 由该隐藏进程显示一次托盘气泡后自动退出；三语文案与「当前状态」离场提示一致。
/// 设备重新上线、锁定指令撤销时投递 --notify-recovered &lt;lang&gt;。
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
        if (ok) log?.Debug($"{(recovered ? "设备上线取消锁定" : "离场预警")}桌面气泡已投递");
        else log?.Warn($"{(recovered ? "设备上线取消锁定" : "离场预警")}桌面气泡投递失败：无可用未锁定交互会话");
    }

    /// <summary>用户会话中的气泡子进程入口：进入消息循环后显示一次系统托盘气泡再退出。</summary>
    public static int ShowBalloon(string? language, bool recovered = false)
    {
        try
        {
            L.SetLanguage(language);
            string title = L.Get("app_name");
            // 气泡使用独立的口语化文案，避免与「当前状态」主标题逐字重复
            string text = L.Get(recovered ? "bubble_returned" : "bubble_departing");
            var iconType = recovered ? ToolTipIcon.Info : ToolTipIcon.Warning;
            bool shown = false;
            using var icon = new NotifyIcon
            {
                Icon = recovered ? SystemIcons.Information : SystemIcons.Warning,
                Visible = true
            };
            // WinForms NotifyIcon 必须在消息循环运行后再调用 ShowBalloonTip；
            // 若 Visible=true 后立即调用，托盘窗口尚未建立，Windows 11 会静默丢弃气泡。
            using var showTimer = new System.Windows.Forms.Timer { Interval = 350 };
            showTimer.Tick += (_, _) =>
            {
                showTimer.Stop();
                try
                {
                    icon.ShowBalloonTip(4000, title, text, iconType);
                    shown = true;
                    NotifyLog($"shown recovered={recovered} lang={language} text={text}");
                }
                catch (Exception ex) { NotifyLog($"ShowBalloonTip failed: {ex.Message}"); }
            };
            using var exitTimer = new System.Windows.Forms.Timer { Interval = 5000 };
            exitTimer.Tick += (_, _) => System.Windows.Forms.Application.ExitThread();
            showTimer.Start();
            exitTimer.Start();
            System.Windows.Forms.Application.Run();
            icon.Visible = false;
            return shown ? 0 : 1;
        }
        catch (Exception ex)
        {
            NotifyLog($"entry failed: {ex.Message}");
            return 1;
        }
    }

    private static void NotifyLog(string message)
    {
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BtUnlock");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "notify.log"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\r\n");
        }
        catch { }
    }
}
