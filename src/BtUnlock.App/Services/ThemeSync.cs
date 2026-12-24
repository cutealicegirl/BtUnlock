using System.Runtime.InteropServices;
using System.Text;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>主题全局同步：窗口 / 任务栏按钮图标、开始菜单与桌面快捷方式图标、Shell 图标缓存。
/// 只改图标与 Shell 提示，不修改进程权限、快捷方式目标/参数或任何检测与解锁逻辑。</summary>
public static class ThemeSync
{
    private const uint WM_SETICON = 0x0080;
    private const int ICON_SMALL = 0;
    private const int ICON_BIG = 1;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private const uint SHCNE_UPDATEITEM = 0x00002000;
    private const uint SHCNE_ASSOCCHANGED = 0x08000000;
    private const uint SHCNF_IDLIST = 0x0000;
    private const uint SHCNF_PATHW = 0x0005;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam,
        uint fuFlags, uint uTimeout, out IntPtr lpdwResult);

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(uint wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

    /// <summary>主题切换时立即同步窗口标题栏、任务栏按钮以及桌面 / 开始菜单 / 固定任务栏快捷方式的图标。</summary>
    public static void RefreshAll(IntPtr hwnd, string themeId)
    {
        RefreshWindowIcon(hwnd, themeId);
        RefreshShortcutIcons(themeId);
        try { SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, IntPtr.Zero, IntPtr.Zero); } catch { }
    }

    /// <summary>显式向窗口发送大 / 小图标消息，绕过 WPF 任务栏图标缓存，让运行中的任务栏按钮立即换图。</summary>
    public static void RefreshWindowIcon(IntPtr hwnd, string themeId)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            using var icon = ThemeResources.LoadThemeIcon(themeId);
            if (icon == null) return;
            var h = icon.Handle;
            SendMessageTimeout(hwnd, WM_SETICON, (IntPtr)ICON_BIG, h, SMTO_ABORTIFHUNG, 1000, out _);
            SendMessageTimeout(hwnd, WM_SETICON, (IntPtr)ICON_SMALL, h, SMTO_ABORTIFHUNG, 1000, out _);
        }
        catch { }
    }

    private static IEnumerable<string> ShortcutPaths()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
        };
        foreach (var root in roots)
        {
            if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) continue;
            foreach (var path in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(path);
                if (name.StartsWith("BtUnlock", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("蓝牙锁", StringComparison.Ordinal))
                    yield return path;
            }
        }
    }

    /// <summary>用当前主题 ICO 更新 BtUnlock 快捷方式的图标位置并通知 Shell 刷新图标缓存；
    /// 保留原快捷方式的目标、参数与工作目录。无权限时静默跳过，不影响功能。</summary>
    public static void RefreshShortcutIcons(string themeId)
    {
        var ico = ThemeResources.ResolveIcoPath(themeId);
        if (ico == null || !File.Exists(ico)) return;
        foreach (var path in ShortcutPaths())
        {
            IShellLinkW? link = null;
            IPersistFile? persist = null;
            try
            {
                var obj = Activator.CreateInstance(Type.GetTypeFromCLSID(
                    new Guid("00021401-0000-0000-C000-000000000046"))!);
                link = obj as IShellLinkW;
                persist = obj as IPersistFile;
                if (link == null || persist == null) continue;
                persist.Load(path, 0);
                // 只更新图标位置，目标 / 参数 / 工作目录保持原样
                link.SetIconLocation(ico, 0);
                persist.Save(path, true);
                IntPtr wpath = Marshal.StringToHGlobalUni(path);
                try { SHChangeNotify(SHCNE_UPDATEITEM, SHCNF_PATHW, wpath, IntPtr.Zero); }
                finally { Marshal.FreeHGlobal(wpath); }
            }
            catch { }
            finally
            {
                if (persist != null) Marshal.ReleaseComObject(persist);
                if (link != null) Marshal.ReleaseComObject(link);
            }
        }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown),
     Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
    }
}
