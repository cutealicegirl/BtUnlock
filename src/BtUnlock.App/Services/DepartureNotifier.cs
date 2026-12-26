using System.Runtime.InteropServices;

namespace BtUnlock.Services;

/// <summary>
/// 桌面离场预警 / 取消锁定系统气泡（不依赖客户端窗口、不加载 WinForms）。
/// SYSTEM 后台代理在检测到离场预警时，通过 WTS 在用户交互会话中拉起 BtUnlockAgent.exe --notify-departure &lt;lang&gt;，
/// 由该隐藏进程显示一次托盘气泡后自动退出；三语文案与「当前状态」离场提示一致。
/// 设备重新上线、锁定指令撤销时投递 --notify-recovered &lt;lang&gt;。
/// </summary>
public static class DepartureNotifier
{
    // 保持非托管窗口过程委托在气泡子进程整个生命周期内存活，防止 GC 回收后回调崩溃
    private static readonly Native.WndProc WndProcDelegate = Native.OnWindowMessage;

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

    /// <summary>用户会话中的气泡子进程入口：Win32 托盘气泡 + 轻量消息循环，显示一次后退出。</summary>
    public static int ShowBalloon(string? language, bool recovered = false)
    {
        IntPtr hwnd = IntPtr.Zero;
        IntPtr hInst = IntPtr.Zero;
        bool classRegistered = false;
        bool iconAdded = false;
        bool shown = false;
        try
        {
            L.SetLanguage(language);
            string title = L.Get("app_name");
            // 气泡使用独立的口语化文案，避免与「当前状态」主标题逐字重复
            string text = L.Get(recovered ? "bubble_returned" : "bubble_departing");
            hInst = Native.GetModuleHandle(IntPtr.Zero);
            var wc = new Native.WNDCLASSEXW
            {
                cbSize = Marshal.SizeOf<Native.WNDCLASSEXW>(),
                lpfnWndProc = WndProcDelegate,
                hInstance = hInst,
                lpszClassName = "BtUnlockNotifyWindow"
            };
            Native.RegisterClassExW(ref wc);
            classRegistered = true;
            hwnd = Native.CreateWindowExW(0, wc.lpszClassName, "", 0, 0, 0, 0, 0,
                Native.HWND_MESSAGE, IntPtr.Zero, hInst, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) return 1;

            var nid = new Native.NOTIFYICONDATAW
            {
                cbSize = Marshal.SizeOf<Native.NOTIFYICONDATAW>(),
                hWnd = hwnd,
                uID = 0x4254,
                uFlags = Native.NIF_ICON | Native.NIF_MESSAGE | Native.NIF_TIP,
                uCallbackMessage = Native.WM_APP_TRAY,
                hIcon = Native.LoadIcon(IntPtr.Zero, new IntPtr(recovered ? 32516 : 32515)), // IDI_INFORMATION / IDI_WARNING
                szTip = title
            };
            // 先注册托盘图标；随后进入消息循环再投递 NIF_INFO，
            // 避免 Windows 11 在托盘窗口尚未建立时静默丢弃气泡。
            iconAdded = Native.Shell_NotifyIconW(Native.NIM_ADD, ref nid);
            long start = Environment.TickCount64;
            bool tipSent = false;
            while (Environment.TickCount64 - start < 5000)
            {
                while (Native.PeekMessageW(out var msg, IntPtr.Zero, 0, 0, Native.PM_REMOVE))
                {
                    Native.TranslateMessageW(ref msg);
                    Native.DispatchMessageW(ref msg);
                }
                if (!tipSent && Environment.TickCount64 - start >= 350)
                {
                    tipSent = true;
                    nid.uFlags = Native.NIF_INFO;
                    nid.szInfo = text;
                    nid.szInfoTitle = title;
                    nid.uTimeoutOrVersion = 4000;
                    nid.dwInfoFlags = recovered ? Native.NIIF_INFO : Native.NIIF_WARNING;
                    shown = Native.Shell_NotifyIconW(Native.NIM_MODIFY, ref nid);
                    NotifyLog($"shown={shown} recovered={recovered} lang={language} text={text}");
                }
                Thread.Sleep(10);
            }
            return shown ? 0 : 1;
        }
        catch (Exception ex)
        {
            NotifyLog($"entry failed: {ex.Message}");
            return 1;
        }
        finally
        {
            if (iconAdded)
            {
                var del = new Native.NOTIFYICONDATAW
                {
                    cbSize = Marshal.SizeOf<Native.NOTIFYICONDATAW>(),
                    hWnd = hwnd,
                    uID = 0x4254
                };
                Native.Shell_NotifyIconW(Native.NIM_DELETE, ref del);
            }
            if (hwnd != IntPtr.Zero) Native.DestroyWindow(hwnd);
            if (classRegistered) Native.UnregisterClassW("BtUnlockNotifyWindow", hInst);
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

    private static class Native
    {
        public const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
        public const int NIF_MESSAGE = 0x0001, NIF_ICON = 0x0002, NIF_TIP = 0x0004, NIF_INFO = 0x0010;
        public const int NIIF_INFO = 0x0001, NIIF_WARNING = 0x0002;
        public const uint PM_REMOVE = 0x0001;
        public const int WM_APP_TRAY = 0x0800 + 1;
        public static readonly IntPtr HWND_MESSAGE = new(-3);

        public delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WNDCLASSEXW
        {
            public int cbSize;
            public int style;
            [MarshalAs(UnmanagedType.FunctionPtr)] public WndProc lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct NOTIFYICONDATAW
        {
            public int cbSize;
            public IntPtr hWnd;
            public int uID;
            public int uFlags;
            public int uCallbackMessage;
            public IntPtr hIcon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
            public int dwState, dwStateMask;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
            public int uTimeoutOrVersion;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
            public int dwInfoFlags;
            public Guid guidItem;
            public IntPtr hBalloonIcon;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSG
        {
            public IntPtr hwnd;
            public uint message;
            public IntPtr wParam, lParam;
            public int time;
            public POINT pt;
            public int lPrivate;
        }

        [StructLayout(LayoutKind.Sequential)] public struct POINT { public int x, y; }

        public static IntPtr OnWindowMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam) =>
            Native.DefWindowProcW(hWnd, msg, wParam, lParam);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern bool Shell_NotifyIconW(int dwMessage, ref NOTIFYICONDATAW lpData);
        [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandle(IntPtr lpModuleName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClassExW(ref WNDCLASSEXW lpwcx);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool UnregisterClassW(string lpClassName, IntPtr hInstance);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr CreateWindowExW(int dwExStyle, string lpClassName, string lpWindowName,
            int dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
        [DllImport("user32.dll")] public static extern bool TranslateMessageW(ref MSG lpMsg);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessageW(ref MSG lpMsg);
    }
}
