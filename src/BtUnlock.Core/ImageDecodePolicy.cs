namespace BtUnlock.Core;

/// <summary>
/// 背景图片按显示尺寸等比缩小解码，避免把 4K/8K 原图整张解压进内存。
/// </summary>
public static class ImageDecodePolicy
{
    public static (int Width, int Height) DecodeSize(int sourceWidth, int sourceHeight, int displayWidth, int displayHeight)
    {
        if (sourceWidth <= 0 || sourceHeight <= 0 || displayWidth <= 0 || displayHeight <= 0)
            return (Math.Max(1, sourceWidth), Math.Max(1, sourceHeight));
        double scale = Math.Min((double)displayWidth / sourceWidth, (double)displayHeight / sourceHeight);
        if (scale >= 1.0) return (sourceWidth, sourceHeight);
        return (Math.Max(1, (int)Math.Round(sourceWidth * scale)),
                Math.Max(1, (int)Math.Round(sourceHeight * scale)));
    }
}
