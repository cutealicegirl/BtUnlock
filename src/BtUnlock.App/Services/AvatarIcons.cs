using System.Windows.Media.Imaging;
using BtUnlock.Models;

namespace BtUnlock.Services;

/// <summary>主题头像图标资源：00 经典原生挂锁 + 01..10 蓝牙娘，默认 05。
/// 编号与主题编号一致（AppThemes），仅影响界面、窗口、任务栏与托盘外观，不参与检测、解锁与安全判定。</summary>
public static class AvatarIcons
{
    public static string DefaultId => ThemeResources.Normalize(AppConfig.DefaultThemeId);

    public static string Normalize(string? id) => ThemeResources.Normalize(id);

    public static Uri PackUri(string? id) => ThemeResources.AvatarUri(id);

    /// <summary>加载 256x256 头像位图（冻结后可跨线程使用），用于窗口/任务栏图标与界面 logo。</summary>
    public static BitmapImage? LoadBitmap(string? id) => ThemeResources.LoadAvatarBitmap(id);

    /// <summary>读取头像 PNG 原始字节，供托盘按系统 DPI 动态合成带状态色圆点的图标。</summary>
    public static byte[]? LoadPngBytes(string? id) => ThemeResources.LoadAvatarBytes(id);
}
