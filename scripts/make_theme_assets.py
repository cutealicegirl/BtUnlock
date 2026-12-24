"""生成主题全局同步所需资源：原生主题头像、11 套主题 ICO、10 张萌娘主题背景图。

输出：
  Assets/avatar/avatar-00.png          原生（非娘化）绿挂锁 + 蓝牙符文，与其他头像统一圆角外形
  Assets/theme-icons/theme-00..10.ico  各主题多尺寸 ICO（任务栏/快捷方式/窗口图标即时切换）
  Assets/theme-bg/bg-01..10.jpg        每位蓝牙娘的专属主题背景（1600x900，与配色/形象呼应）
  scripts/theme-assets-preview.png     资源校验拼图

背景图统一遵循「左侧阅读区低对比、右侧角色柔和呈现」：
主窗口文字集中在左中部，背景左侧保持干净柔和；角色以半透明柔化方式放在右侧，
再由主程序既有的亮度分析 + 自适应文字柔光保证任意背景上的可读性。
"""
import math
import os
import random

from PIL import Image, ImageDraw, ImageFilter, ImageFont

import make_avatar_icons as av
import make_icons as native

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "src", "BtUnlock.App", "Assets")
AVATAR_DIR = os.path.join(ASSETS, "avatar")
ICON_DIR = os.path.join(ASSETS, "theme-icons")
BG_DIR = os.path.join(ASSETS, "theme-bg")
IDS = ["%02d" % i for i in range(0, 11)]
MOE_IDS = ["%02d" % i for i in range(1, 11)]
ICO_SIZES = [256, 128, 64, 48, 40, 32, 24, 20, 16]

# 与 AppThemes.cs 保持一致的主题配色（背景底色 / 强调色 / 柔色 / 是否暗底）
THEME_COLORS = {
    "01": ((244, 250, 247), (16, 185, 129), (231, 248, 241), False),
    "02": ((253, 246, 248), (233, 106, 147), (253, 236, 242), False),
    "03": ((243, 249, 254), (30, 155, 224), (228, 244, 253), False),
    "04": ((255, 249, 240), (232, 145, 42), (254, 242, 224), False),
    "05": ((23, 18, 44), (110, 75, 240), (236, 232, 254), True),
    "06": ((247, 245, 238), (47, 158, 122), (229, 244, 238), False),
    "07": ((255, 251, 244), (53, 183, 148), (230, 248, 242), False),
    "08": ((245, 249, 242), (90, 158, 95), (232, 243, 228), False),
    "09": ((255, 248, 245), (242, 109, 133), (253, 233, 236), False),
    "10": ((243, 246, 251), (31, 95, 168), (230, 239, 249), False),
}

W, H = 1600, 900


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(3))


def mix(c, white_ratio):
    return lerp(c, (255, 255, 255), white_ratio)


def save_ico(path, frames):
    sizes = sorted(frames.keys(), reverse=True)
    base = frames[sizes[0]]
    others = [frames[s] for s in sizes[1:]]
    tmp = path + ".tmp"
    base.save(tmp, format="ICO", sizes=[(s, s) for s in sizes], append_images=others)
    os.replace(tmp, path)


def native_avatar(size=256):
    """原生主题头像：与托盘/应用图标完全一致的圆角底板 + 圆角绿挂锁，无阴影暗边。"""
    return native.render(size, "green")


def base_gradient(aid, bg, accent, soft, dark):
    """底色渐变 + 右侧柔和光晕 + 角部柔色晕染。"""
    canvas = Image.new("RGB", (W, H), bg)
    px = canvas.load()
    top = mix(bg, 0.25) if not dark else lerp(bg, accent, 0.22)
    bottom = mix(soft, 0.15) if not dark else lerp(bg, (8, 6, 20), 0.45)
    for y in range(H):
        t = y / (H - 1)
        row = lerp(top, bottom, t)
        for x in range(W):
            px[x, y] = row
    # 右侧角色背后的柔和主色光晕
    glow = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    gcol = (*accent, 64 if dark else 52)
    gd.ellipse([940, 40, 1680, 880], fill=gcol)
    gd.ellipse([1120, 180, 1560, 700], fill=(*mix(accent, 0.55), 60))
    glow = glow.filter(ImageFilter.GaussianBlur(110))
    return Image.alpha_composite(canvas.convert("RGBA"), glow)


def petal(d, cx, cy, r, fill, angle=0):
    pts = []
    for i in range(5):
        a = angle + i * 2 * math.pi / 5
        pts.append((cx + math.cos(a) * r, cy + math.sin(a) * r))
        a2 = a + math.pi / 5
        pts.append((cx + math.cos(a2) * r * 0.45, cy + math.sin(a2) * r * 0.45))
    d.polygon(pts, fill=fill)


def snowflake(d, cx, cy, r, fill, width=2):
    for i in range(6):
        a = i * math.pi / 3
        x2, y2 = cx + math.cos(a) * r, cy + math.sin(a) * r
        d.line([(cx, cy), (x2, y2)], fill=fill, width=width)
        for k in (0.55, 0.8):
            bx, by = cx + math.cos(a) * r * k, cy + math.sin(a) * r * k
            for s in (-1, 1):
                ba = a + s * 0.7
                d.line([(bx, by), (bx + math.cos(ba) * r * 0.22, by + math.sin(ba) * r * 0.22)],
                       fill=fill, width=max(1, width - 1))


def sparkle(d, cx, cy, r, fill):
    d.polygon([(cx, cy - r), (cx + r * 0.28, cy - r * 0.28), (cx + r, cy),
               (cx + r * 0.28, cy + r * 0.28), (cx, cy + r),
               (cx - r * 0.28, cy + r * 0.28), (cx - r, cy),
               (cx - r * 0.28, cy - r * 0.28)], fill=fill)


def draw_motifs(aid, canvas, accent, soft, dark):
    """每种主题独立的轻量装饰元素，仅点缀不抢文字。"""
    rng = random.Random(2026 + int(aid))
    layer = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    d = ImageDraw.Draw(layer)
    c = (*accent, 58 if dark else 46)
    c2 = (*mix(accent, 0.45), 70 if dark else 62)

    if aid == "01":  # 薄荷清风：气泡与嫩叶
        for _ in range(34):
            x, y, r = rng.randint(60, W - 60), rng.randint(40, H - 40), rng.randint(7, 28)
            d.ellipse([x - r, y - r, x + r, y + r], outline=c, width=2)
        for _ in range(14):
            x, y, r = rng.randint(80, W - 80), rng.randint(60, H - 60), rng.randint(12, 26)
            d.ellipse([x - r, y - r * 0.45, x + r, y + r * 0.45], fill=c2)
    elif aid == "02":  # 樱花微甜：飘落樱花瓣
        for _ in range(46):
            x, y, r = rng.randint(40, W - 40), rng.randint(30, H - 30), rng.randint(7, 20)
            petal(d, x, y, r, c if rng.random() > 0.4 else c2, rng.uniform(0, 6.28))
    elif aid == "03":  # 冰蓝极光：雪花与极光带
        for i in range(4):
            y0 = 120 + i * 190
            pts = [(x, y0 + int(36 * math.sin(x / 190.0 + i))) for x in range(0, W + 40, 40)]
            d.line(pts, fill=(*accent, 34), width=18)
        for _ in range(28):
            snowflake(d, rng.randint(40, W - 40), rng.randint(30, H - 30),
                      rng.randint(8, 22), c, rng.choice([1, 2]))
    elif aid == "04":  # 蜜糖元气：阳光射线与星点
        for i in range(18):
            a = i * math.pi / 9
            x2 = 1240 + math.cos(a) * 1000
            y2 = 220 + math.sin(a) * 1000
            d.line([(1240, 220), (x2, y2)], fill=(*accent, 22), width=22)
        for _ in range(60):
            sparkle(d, rng.randint(40, W - 40), rng.randint(30, H - 30), rng.randint(4, 11), c)
    elif aid == "05":  # 夜紫霓虹：霓虹星点与光环
        for r in (180, 280, 390, 520):
            d.arc([1180 - r, 450 - r, 1180 + r, 450 + r], 0, 360,
                  fill=(148, 110, 255, 38), width=2)
        for _ in range(70):
            neon = (110, 240, 180) if rng.random() > 0.5 else (170, 130, 255)
            sparkle(d, rng.randint(30, W - 30), rng.randint(20, H - 20), rng.randint(3, 10),
                    (*neon, 95))
    elif aid == "06":  # 墨玉和风：水墨圆与竹叶
        for cx, cy, r in [(260, 700, 110), (1380, 180, 150), (980, 820, 80)]:
            d.arc([cx - r, cy - r, cx + r, cy + r], 20, 300, fill=c, width=3)
        for _ in range(22):
            x, y, r = rng.randint(50, W - 50), rng.randint(40, H - 40), rng.randint(14, 32)
            d.ellipse([x - r, y - r * 0.3, x + r, y + r * 0.3], fill=c2)
    elif aid == "07":  # 奶白软萌：嫩芽与圆点
        for _ in range(55):
            x, y, r = rng.randint(40, W - 40), rng.randint(30, H - 30), rng.randint(4, 12)
            d.ellipse([x - r, y - r, x + r, y + r], fill=c)
        for _ in range(16):
            x, y, r = rng.randint(80, W - 80), rng.randint(60, H - 60), rng.randint(14, 28)
            d.ellipse([x - r, y - r * 0.5, x, y + r * 0.5], fill=c2)
            d.ellipse([x, y - r * 0.5, x + r, y + r * 0.5], fill=c2)
    elif aid == "08":  # 森野精灵：叶环与小花
        for _ in range(40):
            x, y, r = rng.randint(40, W - 40), rng.randint(30, H - 30), rng.randint(10, 24)
            d.ellipse([x - r, y - r * 0.42, x + r, y + r * 0.42], fill=c)
        for _ in range(30):
            x, y, r = rng.randint(40, W - 40), rng.randint(30, H - 30), rng.randint(4, 8)
            petal(d, x, y, r, c2, rng.uniform(0, 6.28))
    elif aid == "09":  # 马卡龙糖：马卡龙圆片与爱心
        for _ in range(30):
            x, y, r = rng.randint(40, W - 40), rng.randint(30, H - 30), rng.randint(10, 22)
            d.rounded_rectangle([x - r, y - r * 0.55, x + r, y + r * 0.55],
                                radius=int(r * 0.5), fill=c)
        for _ in range(24):
            x, y, r = rng.randint(40, W - 40), rng.randint(30, H - 30), rng.randint(6, 13)
            d.ellipse([x - r, y - r, x, y], fill=c2)
            d.ellipse([x, y - r, x + r, y], fill=c2)
            d.polygon([(x - r, y), (x + r, y), (x, y + r * 1.5)], fill=c2)
    elif aid == "10":  # 星蓝学院：星图连线与细网格
        for x in range(0, W, 80):
            d.line([(x, 0), (x, H)], fill=(*accent, 14), width=1)
        for y in range(0, H, 80):
            d.line([(0, y), (W, y)], fill=(*accent, 14), width=1)
        stars = [(rng.randint(40, W - 40), rng.randint(30, H - 30)) for _ in range(36)]
        for i, (x, y) in enumerate(stars):
            sparkle(d, x, y, rng.randint(3, 8), c)
            if i > 0 and math.hypot(x - stars[i - 1][0], y - stars[i - 1][1]) < 220:
                d.line([stars[i - 1], (x, y)], fill=(*accent, 24), width=1)
    return Image.alpha_composite(canvas, layer)


def add_character(canvas, aid, dark):
    """右侧柔化融入对应蓝牙娘形象 + 左侧阅读区干净底色。"""
    src = Image.open(av.source_path(aid)).convert("RGBA")
    size = 860
    art = src.resize((size, size), Image.LANCZOS)
    # 轻微柔化，避免角色细节与界面文字争抢注意力
    art = art.filter(ImageFilter.GaussianBlur(1.2))
    alpha = art.getchannel("A").point(lambda a: int(a * (0.72 if dark else 0.62)))
    art.putalpha(alpha)
    # 圆形柔边渐变遮罩，让角色自然融进背景
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).ellipse([30, 10, size - 30, size - 10], fill=255)
    mask = mask.filter(ImageFilter.GaussianBlur(38))
    art.putalpha(Image.composite(art.getchannel("A"), Image.new("L", (size, size), 0), mask))
    canvas.alpha_composite(art, (820, 20))

    # 左侧阅读区覆盖柔和渐变，保证深色/浅色文字都有稳定对比
    wash = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    wd = ImageDraw.Draw(wash)
    if dark:
        for x in range(0, 1250, 4):
            a = int(150 * (1 - x / 1250.0))
            wd.rectangle([x, 0, x + 4, H], fill=(18, 13, 36, a))
    else:
        for x in range(0, 1250, 4):
            a = int(122 * (1 - x / 1250.0))
            wd.rectangle([x, 0, x + 4, H], fill=(255, 255, 255, a))
    return Image.alpha_composite(canvas, wash)


def build_background(aid):
    bg, accent, soft, dark = THEME_COLORS[aid]
    canvas = base_gradient(aid, bg, accent, soft, dark)
    canvas = draw_motifs(aid, canvas, accent, soft, dark)
    canvas = add_character(canvas, aid, dark)
    return canvas.convert("RGB")


def build_preview(bg_imgs, avatar_imgs):
    Wp, Hp = 1120, 680
    canv = Image.new("RGB", (Wp, Hp), (247, 249, 252))
    d = ImageDraw.Draw(canv)
    fb = "C:/Windows/Fonts/msyhbd.ttc"
    fr = "C:/Windows/Fonts/msyh.ttc"
    f_title = ImageFont.truetype(fb, 18)
    f_small = ImageFont.truetype(fr, 12)
    d.text((20, 12), "主题资源校验：原生 00 + 10 位蓝牙娘头像与专属背景", font=f_title, fill=(17, 24, 39))
    names = ["原生", "露米", "桃奈", "雪音", "蜜柑", "霓可", "琴音", "芽芽", "艾莉娅", "玛可", "葵"]
    for i, aid in enumerate(IDS):
        col, row = i % 6, i // 6
        x, y = 20 + col * 182, 54 + row * 200
        a = avatar_imgs[aid].resize((72, 72), Image.LANCZOS)
        canv.paste(a, (x + 46, y), a)
        d.text((x + 36, y + 76), aid + " " + names[i], font=f_small, fill=(40, 50, 65))
        if aid in bg_imgs:
            thumb = bg_imgs[aid].resize((164, 92), Image.LANCZOS)
            canv.paste(thumb, (x, y + 98))
    canv.save(os.path.join(ROOT, "scripts", "theme-assets-preview.png"))


def main():
    os.makedirs(AVATAR_DIR, exist_ok=True)
    os.makedirs(ICON_DIR, exist_ok=True)
    os.makedirs(BG_DIR, exist_ok=True)

    sources = av.load_sources()  # 01..10
    avatar_imgs = {}
    for aid in av.IDS:
        avatar_imgs[aid] = av.tile(sources[aid], 256)
    avatar_imgs["00"] = native_avatar(256)
    avatar_imgs["00"].save(os.path.join(AVATAR_DIR, "avatar-00.png"), optimize=True)

    # 11 套主题 ICO：窗口/任务栏/桌面与开始菜单快捷方式同步
    for aid in IDS:
        icon_src = sources[aid] if aid != "00" else None
        frames = {}
        for sz in ICO_SIZES:
            if icon_src is not None:
                frames[sz] = av.tile(icon_src, sz)
            else:
                frames[sz] = native_avatar(sz)
        save_ico(os.path.join(ICON_DIR, "theme-%s.ico" % aid), frames)

    bg_imgs = {}
    for aid in MOE_IDS:
        img = build_background(aid)
        path = os.path.join(BG_DIR, "bg-%s.jpg" % aid)
        img.save(path, format="JPEG", quality=88, optimize=True, progressive=True)
        bg_imgs[aid] = img
        print(" bg-%s.jpg" % aid, os.path.getsize(path), "bytes")

    build_preview(bg_imgs, avatar_imgs)
    print("ok -> avatar-00, theme-icons(00..10), theme-bg(01..10)")


if __name__ == "__main__":
    main()
