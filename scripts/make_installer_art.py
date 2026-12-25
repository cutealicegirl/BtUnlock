"""生成 BtUnlock 安装/维护/卸载向导的视觉素材（与主界面浅色绿主题一致）。

输出目录：installer/art/
  header.bmp           450x171 (3x) MUI2 页眉位图（安装与维护）
  welcome.bmp          492x942 (3x) MUI2 欢迎/完成页侧栏位图（安装与维护）
  welcome-un.bmp       492x942 (3x) MUI2 卸载确认/完成页侧栏位图
  icon-mode.bmp         48x48  维护方式页图标
  icon-clean.bmp        48x48  卸载后重装进度页图标
  icon-uninstall.bmp    48x48  仅卸载进度页图标
  opt-repair.bmp        24x24  修复安装选项图标
  opt-clean.bmp         24x24  卸载后重装选项图标
  opt-uninstall.bmp     24x24  仅卸载选项图标
  preview.png                 检查用拼图（不打包）

MUI2 的页眉与侧栏位图按 FitControl 缩放，输出 3x 分辨率可保证高 DPI 下文字与图形锐利。
所有 BMP 均为 24 位 RGB，避免 nsDialogs 静态位图控件的透明/兼容问题。
"""
import os
from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ART = os.path.join(ROOT, "installer", "art")
LOGO = os.path.join(ROOT, "src", "BtUnlock.App", "Assets", "app.png")
VERSION = "6.0.1"

FONT_BOLD = "C:/Windows/Fonts/msyhbd.ttc"
FONT_REG = "C:/Windows/Fonts/msyh.ttc"

GREEN = (16, 185, 129)
GREEN_DARK = (5, 150, 105)
GREEN_SOFT = (231, 248, 241)
BLUE = (59, 130, 246)
BLUE_SOFT = (224, 242, 254)
RED = (220, 38, 38)
RED_SOFT = (254, 242, 242)
BG = (247, 249, 252)
TEXT = (17, 24, 39)
SUB = (107, 114, 128)


def font(path, size, scale=1):
    return ImageFont.truetype(path, int(round(size * scale)))


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(3))


def vgrad(w, h, c1, c2):
    strip = Image.new("RGB", (1, h))
    px = strip.load()
    for y in range(h):
        px[0, y] = lerp(c1, c2, y / max(1, h - 1))
    return strip.resize((w, h), Image.BICUBIC)


def save_bmp(img, name):
    img.convert("RGB").save(os.path.join(ART, name), format="BMP")


def make_header():
    s = 8
    w, h = 150 * s, 57 * s
    im = Image.new("RGB", (w, h), (255, 255, 255))
    d = ImageDraw.Draw(im)
    # 底部绿色细线，呼应主界面强调色
    d.rectangle([0, h - 3 * s, w, h], fill=GREEN)
    logo = Image.open(LOGO).convert("RGBA").resize((34 * s, 34 * s), Image.LANCZOS)
    im.paste(logo, (10 * s, 10 * s), logo)
    d.text((51 * s, 11 * s), "BtUnlock", font=font(FONT_BOLD, 15, s), fill=TEXT)
    d.text((51 * s, 33 * s), "v" + VERSION, font=font(FONT_REG, 9, s), fill=SUB)
    im.resize((450, 171), Image.LANCZOS).save(os.path.join(ART, "header.bmp"), format="BMP")


def make_welcome(name, accent, top, bottom, subtitle):
    s = 6
    w, h = 164 * s, 314 * s
    im = vgrad(w, h, top, bottom).convert("RGBA")
    # 柔和装饰圆，保持轻量现代感（独立图层混合，避免实心色块）
    deco = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    dd = ImageDraw.Draw(deco, "RGBA")
    dd.ellipse([-55 * s, -55 * s, 95 * s, 95 * s], fill=(*accent, 26))
    dd.ellipse([95 * s, 215 * s, 215 * s, 335 * s], fill=(*accent, 30))
    im = Image.alpha_composite(im, deco)
    d = ImageDraw.Draw(im, "RGBA")
    # 品牌图标
    logo = Image.open(LOGO).convert("RGBA").resize((104 * s, 104 * s), Image.LANCZOS)
    im.paste(logo, (30 * s, 46 * s), logo)
    d = ImageDraw.Draw(im, "RGBA")

    def center_text(y, text, f, color):
        box = d.textbbox((0, 0), text, font=f)
        tw = box[2] - box[0]
        d.text(((w - tw) / 2, y * s), text, font=f, fill=color)

    center_text(166, "BtUnlock", font(FONT_BOLD, 20, s), TEXT)
    center_text(195, subtitle, font(FONT_REG, 10, s), SUB)
    d.rounded_rectangle([62 * s, 222 * s, 102 * s, 225 * s], radius=2 * s, fill=(*accent, 255))
    center_text(236, "v" + VERSION, font(FONT_REG, 9, s), accent)
    im.convert("RGB").resize((492, 942), Image.LANCZOS).save(
        os.path.join(ART, name), format="BMP"
    )


def glyph_check(d, cx, cy, r, color, s):
    d.line(
        [(cx - 0.42 * r, cy), (cx - 0.10 * r, cy + 0.32 * r), (cx + 0.45 * r, cy - 0.34 * r)],
        fill=color,
        width=max(1, int(0.16 * r)),
        joint="curve",
    )


def glyph_refresh(d, cx, cy, r, color, s):
    # 上下两条圆弧 + 箭头，表达「清理后重装」
    box = [cx - 0.55 * r, cy - 0.55 * r, cx + 0.55 * r, cy + 0.55 * r]
    d.arc(box, start=35, end=195, fill=color, width=max(1, int(0.16 * r)))
    d.arc(box, start=215, end=375, fill=color, width=max(1, int(0.16 * r)))
    # 两个小三角箭头
    d.polygon(
        [
            (cx - 0.58 * r, cy - 0.04 * r),
            (cx - 0.32 * r, cy - 0.28 * r),
            (cx - 0.30 * r, cy + 0.10 * r),
        ],
        fill=color,
    )
    d.polygon(
        [
            (cx + 0.58 * r, cy + 0.04 * r),
            (cx + 0.32 * r, cy + 0.28 * r),
            (cx + 0.30 * r, cy - 0.10 * r),
        ],
        fill=color,
    )


def glyph_trash(d, cx, cy, r, color, s):
    lw = max(1, int(0.14 * r))
    d.line([(cx - 0.45 * r, cy - 0.28 * r), (cx + 0.45 * r, cy - 0.28 * r)], fill=color, width=lw)
    d.rectangle(
        [cx - 0.34 * r, cy - 0.18 * r, cx + 0.34 * r, cy + 0.45 * r],
        outline=color,
        width=lw,
    )
    d.line([(cx - 0.14 * r, cy - 0.42 * r), (cx + 0.14 * r, cy - 0.42 * r)], fill=color, width=lw)
    d.line([(cx - 0.12 * r, cy - 0.06 * r), (cx - 0.12 * r, cy + 0.32 * r)], fill=color, width=lw)
    d.line([(cx + 0.12 * r, cy - 0.06 * r), (cx + 0.12 * r, cy + 0.32 * r)], fill=color, width=lw)


def make_icon(name, size, bg_color, glyph, glyph_color=None, use_logo=False):
    s = 6
    w = h = size * s
    im = Image.new("RGBA", (w, h), (255, 255, 255, 0))
    d = ImageDraw.Draw(im, "RGBA")
    d.rounded_rectangle([0, 0, w - 1, h - 1], radius=int(size * s * 0.24), fill=(*bg_color, 255))
    if use_logo:
        pad = int(size * s * 0.14)
        logo = Image.open(LOGO).convert("RGBA").resize((w - 2 * pad, h - 2 * pad), Image.LANCZOS)
        im.paste(logo, (pad, pad), logo)
    else:
        cx, cy = w / 2, h / 2
        r = size * s * 0.32
        d.ellipse([cx - r * 1.35, cy - r * 1.35, cx + r * 1.35, cy + r * 1.35], fill=(*glyph_color, 255))
        glyph(d, cx, cy, r, (255, 255, 255, 255), s)
    # 合成到白色底，避免 RGBA->RGB 转换时透明圆角变黑
    flat = Image.new("RGB", (w, h), (255, 255, 255))
    flat.paste(im, (0, 0), im)
    out = flat.resize((size, size), Image.LANCZOS)
    out.save(os.path.join(ART, name), format="BMP")
    return out


def make_preview(pieces):
    canv = Image.new("RGB", (560, 430), (238, 241, 247))
    for name, xy in (("welcome.bmp", (16, 16)), ("welcome-un.bmp", (196, 16))):
        im = Image.open(os.path.join(ART, name)).resize((164, 314), Image.LANCZOS)
        canv.paste(im, xy)
    canv.paste(Image.open(os.path.join(ART, "header.bmp")).resize((150, 57), Image.LANCZOS), (376, 16))
    x, y = 376, 90
    for name, im in pieces:
        canv.paste(im, (x, y))
        x += im.width + 10
        if x > 500:
            x, y = 376, y + 66
    canv.save(os.path.join(ART, "preview.png"))


def main():
    os.makedirs(ART, exist_ok=True)
    make_header()
    make_welcome("welcome.bmp", GREEN, BG, GREEN_SOFT, "手机蓝牙解锁电脑")
    make_welcome("welcome-un.bmp", RED, (255, 251, 251), RED_SOFT, "彻底移除程序与数据")
    pieces = [
        ("mode", make_icon("icon-mode.bmp", 48, GREEN_SOFT, None, use_logo=True)),
        ("clean", make_icon("icon-clean.bmp", 48, BLUE_SOFT, glyph_refresh, BLUE)),
        ("uninstall", make_icon("icon-uninstall.bmp", 48, RED_SOFT, glyph_trash, RED)),
        ("repair", make_icon("opt-repair.bmp", 24, GREEN_SOFT, glyph_check, GREEN)),
        ("optclean", make_icon("opt-clean.bmp", 24, BLUE_SOFT, glyph_refresh, BLUE)),
        ("optun", make_icon("opt-uninstall.bmp", 24, RED_SOFT, glyph_trash, RED)),
    ]
    make_preview(pieces)
    print("ok ->", ART)


if __name__ == "__main__":
    main()
