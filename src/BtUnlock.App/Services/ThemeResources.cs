using System.Drawing;
using System.Windows.Media.Imaging;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>主题资源统一入口：头像（00 原生 + 01..10 蓝牙娘）、各主题多尺寸 ICO、10 张萌娘专属背景图。
/// 所有资源随程序集内嵌（pack://），同时可在安装目录释放给凭据提供程序 / Shell 快捷方式使用；
/// 仅影响外观，不参与任何检测、解锁与安全判定。</summary>
public static class ThemeResources
{
    public static string Normalize(string? id) => AppConfig.NormalizeThemeId(id);

    /// <summary>是否娘化主题（01..10）；00 为经典原生主题。</summary>
    public static bool IsMoe(string? id) => AppThemes.IsMoe(id);

    public static Uri AvatarUri(string? id) =>
        new($"pack://application:,,,/Assets/avatar/avatar-{Normalize(id)}.png", UriKind.Absolute);

    public static Uri IconUri(string? id) =>
        new($"pack://application:,,,/Assets/theme-icons/theme-{Normalize(id)}.ico", UriKind.Absolute);

    /// <summary>娘化主题自带背景图 pack URI；原生主题没有角色背景图。</summary>
    public static Uri? BackgroundUri(string? id)
    {
        var key = Normalize(id);
        return IsMoe(key)
            ? new Uri($"pack://application:,,,/Assets/theme-bg/bg-{key}.jpg", UriKind.Absolute)
            : null;
    }

    public static BitmapImage LoadAvatarBitmap(string? id)
    {
        var bi = new BitmapImage();
        bi.BeginInit();
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.UriSource = AvatarUri(id);
        bi.EndInit();
        bi.Freeze();
        return bi;
    }

    public static BitmapImage? LoadBackgroundBitmap(string? id)
    {
        var uri = BackgroundUri(id);
        if (uri == null) return null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.UriSource = uri;
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }

    public static byte[]? LoadAvatarBytes(string? id)
    {
        try
        {
            var sri = System.Windows.Application.GetResourceStream(AvatarUri(id));
            if (sri == null) return null;
            using var s = sri.Stream;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    public static bool IsBuiltInBackground(string? path) =>
        !string.IsNullOrWhiteSpace(path) && path.StartsWith("pack://", StringComparison.OrdinalIgnoreCase);

    /// <summary>获取主题 ICO 的本地文件路径：优先安装目录（与快捷方式共享），
    /// 其次运行目录，最后从内嵌资源释放到数据目录，确保非安装运行也能即时换图标。</summary>
    public static string? ResolveIcoPath(string? id)
    {
        var key = Normalize(id);
        var file = $"theme-{key}.ico";
        var candidates = new[]
        {
            Path.Combine(AppConfig.InstallDir, "Assets", "theme-icons", file),
            Path.Combine(AppContext.BaseDirectory, "Assets", "theme-icons", file),
            Path.Combine(AppConfig.DataDir, "theme-icons", file)
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        try
        {
            var sri = System.Windows.Application.GetResourceStream(IconUri(key));
            if (sri == null) return null;
            var dir = Path.Combine(AppConfig.DataDir, "theme-icons");
            Directory.CreateDirectory(dir);
            var target = Path.Combine(dir, file);
            using (var s = sri.Stream)
            using (var fs = File.Create(target))
                s.CopyTo(fs);
            return target;
        }
        catch { return null; }
    }

    /// <summary>加载主题多尺寸 Icon，用于发送 WM_SETICON 强制刷新任务栏按钮图标。</summary>
    public static Icon? LoadThemeIcon(string? id)
    {
        var path = ResolveIcoPath(id);
        if (path == null) return null;
        try { return new Icon(path); }
        catch { return null; }
    }
}
