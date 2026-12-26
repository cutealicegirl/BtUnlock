using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices.WindowsRuntime;
using BtUnlock.Models;
using Windows.Storage;
using Windows.System.UserProfile;

namespace BtUnlock.Services;

/// <summary>
/// 在 Windows 锁屏背景上叠加应用功能提示（图标 + 文字），使用 WinRT LockScreen.SetImageFileAsync，
/// 兼容 Windows 10/11 家庭版与专业版，卸载时可恢复原锁屏壁纸。
/// </summary>
public static class LockScreenHintService
{
    private static readonly string HintImagePath = Path.Combine(AppConfig.DataDir, "lockscreen-hint.png");
    private static readonly string BackupImagePath = Path.Combine(AppConfig.DataDir, "lockscreen-original.png");

    public static bool HasBackup => File.Exists(BackupImagePath);

    public static string GeneratePreview(string title, string subTitle, int width = 1280, int height = 720)
    {
        Directory.CreateDirectory(AppConfig.DataDir);
        var path = Path.Combine(AppConfig.DataDir, "lockscreen-preview.png");
        Render(path, title, subTitle, width, height);
        return path;
    }

    private static void Render(string path, string title, string subTitle, int width, int height)
    {
        using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

        // 深色渐变背景（Windows 锁屏通常为深色，提示文字放在右下角避免遮挡时钟）
        using (var brush = new LinearGradientBrush(new Rectangle(0, 0, width, height),
                   Color.FromArgb(18, 24, 38), Color.FromArgb(8, 12, 22), 45f))
            g.FillRectangle(brush, 0, 0, width, height);

        var scale = width / 1280f;
        // 底部提示条
        int barH = (int)(112 * scale);
        int barY = height - barH - (int)(48 * scale);
        var barRect = new RectangleF(48 * scale, barY, width - 96 * scale, barH);
        using (var roundedPath = RoundedPath(barRect, 16 * scale))
        using (var panel = new SolidBrush(Color.FromArgb(195, 22, 30, 48)))
            g.FillPath(panel, roundedPath);
        using (var roundedPath = RoundedPath(barRect, 16 * scale))
        using (var border = new Pen(Color.FromArgb(120, 78, 165, 255), 1.5f * scale))
            g.DrawPath(border, roundedPath);

        // 品牌徽章（蓝底圆角方块 + 白色挂锁 + 蓝牙符文）
        float cy = barY + barH / 2f;
        DrawBrandGlyph(g, 104 * scale, cy, 86 * scale);

        using var fontTitle = new Font("Microsoft YaHei UI", 17 * scale, FontStyle.Bold);
        using var fontSub = new Font("Microsoft YaHei UI", 11 * scale);
        using var brushWhite = new SolidBrush(Color.FromArgb(245, 250, 255));
        using var brushDim = new SolidBrush(Color.FromArgb(165, 195, 230));
        g.DrawString(string.IsNullOrWhiteSpace(title) ? L.Get("hint_default_title") : title,
            fontTitle, brushWhite, 156 * scale, barY + 22 * scale);
        g.DrawString(string.IsNullOrWhiteSpace(subTitle) ? L.Get("hint_default_sub") : subTitle,
            fontSub, brushDim, 156 * scale, barY + 62 * scale);

        // 右上角小标识
        using var fontTag = new Font("Segoe UI", 10 * scale);
        g.DrawString("BtUnlock", fontTag, brushDim, width - 140 * scale, 42 * scale);

        bmp.Save(path, ImageFormat.Png);
    }

    // 1024-grid brand glyph: no outer box, big bright-green padlock with white bluetooth rune.
    private static void DrawBrandGlyph(Graphics g, float centerX, float centerY, float side)
    {
        float x = centerX - side / 2f, y = centerY - side / 2f;
        float u = side / 1024f;
        var box = new RectangleF(x, y, side, side);

        var oldMode = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        using var lockPath = new GraphicsPath(FillMode.Winding);
        float cx = x + 512 * u, cyTop = y + 392 * u, ro = 300 * u, ri = 172 * u;
        using (var ring = new GraphicsPath(FillMode.Alternate))
        {
            ring.AddEllipse(cx - ro, cyTop - ro, ro * 2, ro * 2);
            ring.AddEllipse(cx - ri, cyTop - ri, ri * 2, ri * 2);
            lockPath.AddPath(ring, false);
        }
        lockPath.AddRectangle(new RectangleF(cx - ro, cyTop, ro - ri, 120 * u));
        lockPath.AddRectangle(new RectangleF(cx + ri, cyTop, ro - ri, 120 * u));
        using (var body = RoundedPath(new RectangleF(x + 96 * u, y + 452 * u, 832 * u, 508 * u), 150 * u))
            lockPath.AddPath(body, false);

        using (var grad = new LinearGradientBrush(box, Color.FromArgb(104, 246, 152), Color.FromArgb(0, 190, 106), 90f))
            g.FillPath(grad, lockPath);

        float rcx = x + 512 * u, rcy = y + 706 * u, rs = 172 * u;
        float penW = Math.Max(1.4f, 54 * u);
        using (var pen = new Pen(Color.White, penW)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
        })
        {
            g.DrawLine(pen, rcx, rcy - rs, rcx, rcy + rs);
            g.DrawLines(pen, new[]
            {
                new PointF(rcx, rcy - rs),
                new PointF(rcx + 0.66f * rs, rcy - 0.34f * rs),
                new PointF(rcx, rcy),
                new PointF(rcx + 0.66f * rs, rcy + 0.34f * rs),
                new PointF(rcx, rcy + rs)
            });
            g.DrawLine(pen, rcx - 0.66f * rs, rcy - 0.44f * rs, rcx + 0.66f * rs, rcy + 0.44f * rs);
            g.DrawLine(pen, rcx - 0.66f * rs, rcy + 0.44f * rs, rcx + 0.66f * rs, rcy - 0.44f * rs);
        }

        g.SmoothingMode = oldMode;
    }

    private static GraphicsPath RoundedPath(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = radius * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public static (bool Ok, string Message) Apply()
    {
        try
        {
            var cfg = AppConfig.Load();
            Directory.CreateDirectory(AppConfig.DataDir);
            if (!HasBackup)
            {
                try
                {
                    var uri = LockScreen.OriginalImageFile;
                    if (uri != null && uri.IsFile && File.Exists(uri.LocalPath))
                        File.Copy(uri.LocalPath, BackupImagePath, true);
                }
                catch { }
            }
            Render(HintImagePath, cfg.LockScreenHintText, cfg.LockScreenHintSubText, 1920, 1080);
            var file = StorageFile.GetFileFromPathAsync(HintImagePath).AsTask().GetAwaiter().GetResult();
            LockScreen.SetImageFileAsync(file).AsTask().GetAwaiter().GetResult();
            return (true, L.Get("hint_ok_applied"));
        }
        catch (Exception ex)
        {
            App.Log.Technical("LockScreen.SetImageFileAsync failed: " + ex.Message);
            return (false, L.Get("hint_err_apply"));
        }
    }

    /// <summary>Windows 内置默认锁屏壁纸路径。</summary>
    public static string DefaultWallpaperPath
    {
        get
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Web", "Screen");
            foreach (var name in new[] { "img100.jpg", "img101.jpg", "img102.jpg" })
            {
                string p = Path.Combine(dir, name);
                if (File.Exists(p)) return p;
            }
            return "";
        }
    }

    /// <summary>恢复 Windows 系统默认锁屏壁纸，并清除本软件生成的提示背景。</summary>
    public static (bool Ok, string Message) RestoreDefault()
    {
        try
        {
            string def = DefaultWallpaperPath;
            if (string.IsNullOrEmpty(def)) return (false, L.Get("hint_err_no_default"));
            var file = StorageFile.GetFileFromPathAsync(def).AsTask().GetAwaiter().GetResult();
            LockScreen.SetImageFileAsync(file).AsTask().GetAwaiter().GetResult();
            try { if (File.Exists(HintImagePath)) File.Delete(HintImagePath); } catch { }
            try { if (File.Exists(BackupImagePath)) File.Delete(BackupImagePath); } catch { }
            try
            {
                var cfg = AppConfig.Load();
                cfg.ShowLockScreenHint = false;
                cfg.Save();
            }
            catch { }
            return (true, L.Get("hint_ok_default"));
        }
        catch (Exception ex) { App.Log.Technical("RestoreDefault failed: " + ex.Message); return (false, L.Get("hint_err_default")); }
    }

    public static (bool Ok, string Message) Restore()
    {
        if (HasBackup)
        {
            try
            {
                var file = StorageFile.GetFileFromPathAsync(BackupImagePath).AsTask().GetAwaiter().GetResult();
                LockScreen.SetImageFileAsync(file).AsTask().GetAwaiter().GetResult();
                return (true, L.Get("hint_ok_original"));
            }
            catch (Exception ex) { App.Log.Technical("Restore backup failed: " + ex.Message); return (false, L.Get("hint_err_restore")); }
        }
        return RestoreDefault();
    }
}
