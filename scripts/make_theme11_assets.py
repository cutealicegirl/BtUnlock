"""生成第 11 套主题（璃夏 · 珊瑚夏风）资源与锁屏磁贴预渲染 BGRA 文件。

输出：
  bluetooth-girl-concepts/蓝牙娘11.png       与 01..10 同目录的方形形象稿
  Assets/avatar/avatar-11.png                256x256 圆角头像
  Assets/theme-icons/theme-11.ico            多尺寸主题 ICO
  Assets/theme-bg/bg-11.jpg                  1600x900 单人全身插画背景
  Assets/tile-badges/tile-00..11.bin         192x192 预乘 BGRA（供锁屏 CP 直读，不依赖 WIC）
  scripts/theme11-preview.png                新主题与托盘图标校验图
"""
import os
import shutil
import sys

from PIL import Image, ImageDraw, ImageFont

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import make_avatar_icons as av
import make_theme_assets as ta

ROOT = ta.ROOT
ASSETS = ta.ASSETS
BG_DIR = ta.BG_DIR
TILE_DIR = os.path.join(ASSETS, "tile-badges")
TILE_SIZE = 192

STATES = {
    "蓝 · 检测中": (59, 130, 246),
    "绿 · 在场": (16, 185, 129),
    "黄 · 暂停": (245, 158, 11),
    "红 · 异常": (239, 68, 68),
}


def premultiplied_bgra(rgba):
    """把 RGBA 图像转为 top-down 预乘 BGRA 原始字节（与 32bppPBGRA 完全一致）。"""
    px = rgba.convert("RGBA").tobytes()
    out = bytearray(len(px))
    for i in range(0, len(px), 4):
        r, g, b, a = px[i], px[i + 1], px[i + 2], px[i + 3]
        f = a / 255.0
        out[i] = int(b * f + 0.5)
        out[i + 1] = int(g * f + 0.5)
        out[i + 2] = int(r * f + 0.5)
        out[i + 3] = a
    return bytes(out)


def build_tile_badges():
    os.makedirs(TILE_DIR, exist_ok=True)
    for i in range(0, 12):
        aid = "%02d" % i
        p = os.path.join(ta.AVATAR_DIR, "avatar-%s.png" % aid)
        assert os.path.exists(p), p
        im = Image.open(p).convert("RGBA").resize((TILE_SIZE, TILE_SIZE), Image.LANCZOS)
        # 锁屏磁贴留一小圈透明边，避免圆角头像贴到磁贴边界
        pad = int(TILE_SIZE * 0.04)
        canvas = Image.new("RGBA", (TILE_SIZE, TILE_SIZE), (0, 0, 0, 0))
        canvas.alpha_composite(im.resize((TILE_SIZE - pad * 2, TILE_SIZE - pad * 2), Image.LANCZOS),
                               (pad, pad))
        raw = premultiplied_bgra(canvas)
        assert len(raw) == TILE_SIZE * TILE_SIZE * 4
        with open(os.path.join(TILE_DIR, "tile-%s.bin" % aid), "wb") as f:
            f.write(raw)
    print("tile-badges: 12 x %dx%d premultiplied BGRA" % (TILE_SIZE, TILE_SIZE))


def build_tray_preview():
    """预览新托盘合成：人物放大 1.12 倍 + 状态圆点缩小至 26%。"""
    W, H = 940, 210
    canv = Image.new("RGB", (W, H), (242, 245, 250))
    d = ImageDraw.Draw(canv)
    fb = "C:/Windows/Fonts/msyhbd.ttc"
    fr = "C:/Windows/Fonts/msyh.ttc"
    d.text((18, 10), "新托盘图标预览：人物放大 1.12x + 状态圆点 26%（05 霓可 / 11 璃夏）",
           font=ImageFont.truetype(fb, 15), fill=(25, 35, 50))
    d.rectangle([0, 118, W, H], fill=(28, 32, 42))
    d.text((18, 124), "深色任务栏", font=ImageFont.truetype(fr, 11), fill=(205, 214, 228))
    for aid, row in (("05", 0), ("11", 1)):
        src = Image.open(os.path.join(ta.AVATAR_DIR, "avatar-%s.png" % aid)).convert("RGBA")
        for col, (label, color) in enumerate(STATES.items()):
            for sz in (32, 24, 16):
                ss = 4
                big = sz * ss
                # 1.12x 放大，居中裁切，让面部占更大比例
                zoom = 1.12
                z = int(round(big * zoom))
                off = (z - big) // 2
                zoomed = src.resize((z, z), Image.LANCZOS).crop((off, off, off + big, off + big))
                dot = int(round(big * 0.26))
                pad = int(round(big * 0.03))
                ring = int(round(big * 0.028))
                x = big - dot - pad
                y = big - dot - pad
                bd = Image.new("RGBA", (big, big), (0, 0, 0, 0))
                bd_d = ImageDraw.Draw(bd)
                bd_d.ellipse([x - ring, y - ring, x + dot + ring, y + dot + ring],
                             fill=(255, 255, 255, 245))
                bd_d.ellipse([x, y, x + dot, y + dot], fill=(*color, 255))
                out = Image.alpha_composite(zoomed, bd).resize((sz, sz), Image.LANCZOS)
                y0 = 44 + row * 82 + (32 - sz) // 2
                x0 = 30 + col * 148 + (32 - sz) // 2
                canv.paste(out, (x0, y0), out)
            d.text((30 + col * 148, 44 + row * 82 + 38), aid + " " + label,
                   font=ImageFont.truetype(fr, 10),
                   fill=(40, 50, 65) if row == 0 else (205, 214, 228))
    canv.save(os.path.join(ROOT, "scripts", "theme11-preview.png"))


def main():
    src_portrait = os.path.join(ROOT, "bluetooth-girl-concepts", "char11_rika.png")
    dst_portrait = av.source_path("11")
    assert os.path.exists(src_portrait), src_portrait
    shutil.copyfile(src_portrait, dst_portrait)

    # 头像与多尺寸 ICO
    portrait = Image.open(dst_portrait)
    av.tile(portrait, 256).save(os.path.join(ta.AVATAR_DIR, "avatar-11.png"), optimize=True)
    av.save_ico(os.path.join(ta.ICON_DIR, "theme-11.ico"),
                {sz: av.tile(portrait, sz) for sz in ta.ICO_SIZES})

    # 背景：单人全身 ZZZ 风格插画
    bg_src = os.path.join(ROOT, "scripts", "generated-zzz", "zzz11_rika.png")
    assert os.path.exists(bg_src), bg_src
    bg = Image.open(bg_src).convert("RGB").resize((1600, 900), Image.LANCZOS)
    bg.save(os.path.join(BG_DIR, "bg-11.jpg"), format="JPEG", quality=88,
            optimize=True, progressive=True)

    build_tile_badges()
    build_tray_preview()
    print("ok -> avatar-11, theme-11.ico, bg-11.jpg, tile-00..11.bin")


if __name__ == "__main__":
    main()
