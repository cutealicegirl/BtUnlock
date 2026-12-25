"""生成 BtUnlock 图标审美优化方案（仅用于方案展示，不覆盖现有应用图标）。

共同约束：锁内部嵌套蓝牙符文，保持绿色主色系；变化锁形、蓝牙配色与质感风格。
输出：icon-concepts/*.png (512x512)、overview.png、overview-dark.png
"""
import math
import os
from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "icon-concepts")
U = 1024.0
S = 2048
s = S / U
FONT_B = "C:/Windows/Fonts/msyhbd.ttc"
FONT_R = "C:/Windows/Fonts/msyh.ttc"

GREEN = (16, 185, 129)
GREEN_L = (104, 246, 152)
GREEN_D = (0, 150, 95)
EMERALD = (5, 150, 105)
MINT = (167, 243, 208)
CYAN = (34, 211, 238)
SKY = (56, 189, 248)
TEAL = (13, 148, 136)
DARK = (12, 24, 34)
WHITE = (255, 255, 255)
SUB = (107, 114, 128)


def L(v):
    return v * s


def blank(alpha=0):
    return Image.new("RGBA", (S, S), (0, 0, 0, alpha))


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(3))


def grad(c1, c2, diag=False, w=S, h=S):
    if not diag:
        g = Image.new("RGBA", (1, h))
        d = ImageDraw.Draw(g)
        for y in range(h):
            d.point((0, y), fill=(*lerp(c1, c2, y / max(1, h - 1)), 255))
        return g.resize((w, h), Image.BICUBIC)
    g = Image.new("RGBA", (w, h))
    px = g.load()
    for y in range(0, h, 4):
        for x in range(0, w, 4):
            t = (x / w * 0.55 + y / h * 0.45)
            c = (*lerp(c1, c2, min(1.0, t)), 255)
            for yy in range(y, min(y + 4, h)):
                for xx in range(x, min(x + 4, w)):
                    px[xx, yy] = c
    return g


def fill_mask(mask, color_or_img):
    out = blank()
    if isinstance(color_or_img, tuple):
        c = color_or_img
        rgba = c if len(c) == 4 else (*c, 255)
        out.paste(rgba, (0, 0), mask)
    else:
        out.paste(color_or_img.convert("RGBA"), (0, 0), mask)
    return out


def stroke(d, pts, width, color=255):
    w = int(round(width))
    d.line([(int(x), int(y)) for x, y in pts], fill=color, width=w, joint="curve")
    r = w / 2.0
    for x, y in pts:
        d.ellipse([x - r, y - r, x + r, y + r], fill=color)


def shackle_mask(ro=300, ri=172, cy=392, leg=120, cx=512, thickness=None):
    m = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(m)
    cx, cy, ro, ri = L(cx), L(cy), L(ro), L(ri)
    if thickness is not None:
        ri = ro - thickness * s
    d.ellipse([cx - ro, cy - ro, cx + ro, cy + ro], fill=255)
    d.rectangle([cx - ro, cy, cx - ri, cy + L(leg)], fill=255)
    d.rectangle([cx + ri, cy, cx + ro, cy + L(leg)], fill=255)
    d.ellipse([cx - ri, cy - ri, cx + ri, cy + ri], fill=0)
    d.rectangle([cx - ri, cy - 2, cx + ri, cy + L(leg)], fill=0)
    return m


def body_mask(kind="rounded", box=(96, 452, 928, 960), radius=150):
    m = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(m)
    x0, y0, x1, y1 = [L(v) for v in box]
    if kind == "rounded":
        d.rounded_rectangle([x0, y0, x1, y1], radius=L(radius), fill=255)
    elif kind == "squircle":
        n = 4.2
        cx, cy = (x0 + x1) / 2, (y0 + y1) / 2
        a, b = (x1 - x0) / 2, (y1 - y0) / 2
        pts = []
        for i in range(360):
            t = math.radians(i)
            ct, st = math.cos(t), math.sin(t)
            xx = cx + a * math.copysign(abs(ct) ** (2 / n), ct)
            yy = cy + b * math.copysign(abs(st) ** (2 / n), st)
            pts.append((xx, yy))
        d.polygon(pts, fill=255)
    elif kind == "shield":
        top, bot = y0, y1 + L(20)
        mid = (x0 + x1) / 2
        pts = [
            (x0 + L(40), top), (x1 - L(40), top),
            (x1, top + L(40)), (x1 - L(30), y0 + (bot - y0) * 0.62),
            (mid + L(140), bot - L(36)), (mid, bot),
            (mid - L(140), bot - L(36)), (x0 + L(30), y0 + (bot - y0) * 0.62),
            (x0, top + L(40)),
        ]
        d.polygon(pts, fill=255)
        d.rounded_rectangle([x0, top, x1, top + L(90)], radius=L(40), fill=255)
    elif kind == "capsule":
        d.rounded_rectangle([x0, y0, x1, y1], radius=L((y1 - y0) / s / 2), fill=255)
    elif kind == "arch":
        d.rounded_rectangle([x0, y0, x1, y1], radius=L(radius), fill=255)
        d.ellipse([x0, y0 - L(60), x1, y0 + L(160)], fill=255)
    return m


def union(*masks):
    m = Image.new("L", (S, S), 0)
    for x in masks:
        m = ImageChops.lighter(m, x)
    return m


def rune_mask(cx=512, cy=706, r=172, width=58, kind="classic"):
    m = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(m)
    cx, cy, r = L(cx), L(cy), L(r)
    w = L(width)
    vertical = [(cx, cy - r), (cx, cy + r)]
    loops = [
        (cx, cy - r), (cx + 0.66 * r, cy - 0.34 * r), (cx, cy),
        (cx + 0.66 * r, cy + 0.34 * r), (cx, cy + r),
    ]
    x1 = [(cx - 0.66 * r, cy - 0.44 * r), (cx + 0.66 * r, cy + 0.44 * r)]
    x2 = [(cx - 0.66 * r, cy + 0.44 * r), (cx + 0.66 * r, cy - 0.44 * r)]
    for p in (vertical, loops, x1, x2):
        stroke(d, p, w)
    return m


def compose(body, rune, body_fill, rune_fill, shackle=None, shackle_fill=None):
    """把锁身/锁梁填色，再叠加蓝牙符文；rune_fill 可为颜色或图像"""
    out = blank()
    if shackle is not None:
        out = Image.alpha_composite(out, fill_mask(shackle, shackle_fill or body_fill))
    out = Image.alpha_composite(out, fill_mask(body, body_fill))
    out = Image.composite(fill_mask(rune, rune_fill), out, rune)
    return out


def shadow(base, mask, dx=0, dy=24, blur=26, color=(0, 90, 60, 70)):
    sh = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    solid = Image.new("RGBA", (S, S), color)
    sh.paste(solid, (0, 0), mask)
    sh = sh.filter(ImageFilter.GaussianBlur(L(blur)))
    base.alpha_composite(sh, (int(L(dx)), int(L(dy))))
    return base


def outline(mask, width, color):
    """向外膨胀 mask 并减去原蒙版，得到均匀外描边"""
    r = L(width) / 2.0
    dil = mask.copy()
    for k in (0.4, 0.75, 1.0):
        d = r * k
        for a in range(16):
            ang = a * math.pi / 8
            dil = ImageChops.lighter(dil, ImageChops.offset(mask, int(round(math.cos(ang) * d)), int(round(math.sin(ang) * d))))
    return fill_mask(ImageChops.subtract(dil, mask), color)


def circle_bg(color, inset=32):
    m = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(m)
    d.ellipse([L(inset), L(inset), L(U - inset), L(U - inset)], fill=255)
    return m


def round_bg(color, inset=28, radius=220):
    m = Image.new("L", (S, S), 0)
    d = ImageDraw.Draw(m)
    d.rounded_rectangle([L(inset), L(inset), L(U - inset), L(U - inset)], radius=L(radius), fill=255)
    return m


def finish(img, name):
    out = img.resize((512, 512), Image.LANCZOS)
    out.save(os.path.join(OUT, name + ".png"))
    return out


# ---------- 16 个方案 ----------

def c01_flat():
    """经典扁平：圆润比例 + 纯白蓝牙，去掉渐变与外框"""
    sh = shackle_mask(ro=286, ri=178, cy=390, leg=118)
    bd = body_mask("rounded", (104, 456, 920, 948), radius=148)
    m = union(sh, bd)
    return compose(bd, rune_mask(cy=702, r=160, width=60), GREEN, WHITE, sh, GREEN)


def c02_soft_gradient():
    """柔光渐变：细锁梁 + 顶部高光 + 青白蓝牙"""
    sh = shackle_mask(ro=296, ri=196, cy=386, leg=118)
    bd = body_mask("squircle", (100, 448, 924, 956))
    g = grad((86, 235, 165), (0, 168, 108))
    base = compose(bd, rune_mask(cy=704, r=160, width=56), g, (240, 255, 250), sh, grad((120, 244, 184), (10, 180, 120)))
    # 顶部柔光弧
    hl = Image.new("L", (S, S), 0)
    ImageDraw.Draw(hl).ellipse([L(180), L(480), L(844), L(650)], fill=90)
    hl = Image.composite(hl, Image.new("L", (S, S), 0), bd)
    base = Image.alpha_composite(base, fill_mask(hl, (255, 255, 255, 60)))
    return base


def c03_monoline():
    """线性描边：无填充，锁与蓝牙同为绿色线条（锁梁止于锁身边缘）"""
    sh = shackle_mask(ro=300, ri=224, cy=388, leg=116)
    bd = body_mask("rounded", (112, 462, 912, 944), radius=140)
    out = blank()
    sh_a = outline(sh, 26, GREEN).split()[3]
    bd_a = outline(bd, 12, GREEN).split()[3]
    sh_line = ImageChops.subtract(ImageChops.subtract(sh_a, bd), bd_a)
    out = Image.alpha_composite(out, fill_mask(sh_line, GREEN))
    out = Image.alpha_composite(out, outline(bd, 26, GREEN))
    out = Image.alpha_composite(out, fill_mask(rune_mask(cy=702, r=150, width=44), GREEN_D))
    return out


def c04_chunky():
    """饱满胶囊：粗短锁梁 + 高圆角胖锁身 + 亮青蓝牙"""
    sh = shackle_mask(ro=250, ri=140, cy=400, leg=100)
    bd = body_mask("capsule", (88, 440, 936, 956))
    out = shadow(blank(), union(sh, bd), dy=22, blur=24, color=(0, 80, 55, 55))
    return compose(bd, rune_mask(cy=700, r=156, width=62), grad((90, 232, 162), (6, 176, 114)), CYAN, sh, (24, 190, 125))


def c05_shield():
    """盾形徽章：锁身取盾牌轮廓，蓝牙居中"""
    sh = shackle_mask(ro=268, ri=172, cy=350, leg=96)
    bd = body_mask("shield", (120, 430, 904, 946))
    m = union(sh, bd)
    out = shadow(blank(), m, dy=20, blur=22, color=(0, 90, 60, 60))
    out = compose(bd, rune_mask(cy=690, r=150, width=56), grad((72, 224, 152), (0, 150, 100)), WHITE, sh, GREEN_D)
    return out


def c06_soft3d():
    """柔光立体：锁体凸起投影 + 内凹蓝牙"""
    sh = shackle_mask(ro=292, ri=184, cy=386, leg=116)
    bd = body_mask("squircle", (100, 450, 924, 952))
    m = union(sh, bd)
    out = shadow(blank(), m, dy=34, blur=34, color=(0, 70, 48, 95))
    bg = grad((118, 244, 184), (0, 165, 108), diag=True)
    out = compose(bd, rune_mask(cy=704, r=158, width=58), bg, (215, 255, 255), sh, grad((150, 250, 200), (10, 170, 112)))
    # 顶部高光
    hl = Image.new("L", (S, S), 0)
    ImageDraw.Draw(hl).rounded_rectangle([L(150), L(476), L(874), L(560)], radius=L(40), fill=120)
    out = Image.alpha_composite(out, fill_mask(Image.composite(hl, Image.new("L", (S, S), 0), bd), (255, 255, 255, 55)))
    return out


def c07_isometric():
    """等距 2.5D：带右侧与底部厚度，正面嵌蓝牙"""
    sh = shackle_mask(ro=272, ri=174, cy=376, leg=110)
    bd = body_mask("rounded", (110, 448, 900, 930), radius=136)
    m = union(sh, bd)
    out = shadow(blank(), m, dx=28, dy=44, blur=30, color=(0, 60, 45, 80))
    # 厚度层
    thick = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    for off in range(1, 49):
        k = off / 48
        c = lerp((0, 132, 90), (0, 66, 50), k)
        thick.alpha_composite(fill_mask(m, c), (int(L(off * 1.3)), int(L(off * 1.3))))
    out = Image.alpha_composite(out, thick)
    out = compose(bd, rune_mask(cy=692, r=148, width=54), grad((92, 236, 166), (8, 178, 116)), (236, 255, 250), sh, (24, 196, 132))
    return out


def c08_glass():
    """玻璃拟态：半透明磨砂锁体 + 高光描边 + 青色蓝牙"""
    bg = circle_bg((232, 248, 242), inset=12)
    out = fill_mask(bg, grad((226, 250, 240), (196, 236, 222)))
    sh = shackle_mask(ro=286, ri=184, cy=386, leg=112)
    bd = body_mask("squircle", (108, 452, 916, 944))
    m = union(sh, bd)
    out = shadow(out, m, dy=26, blur=28, color=(0, 110, 80, 65))
    out = Image.alpha_composite(out, fill_mask(sh, (255, 255, 255, 150)))
    out = Image.alpha_composite(out, fill_mask(bd, (255, 255, 255, 170)))
    out = Image.alpha_composite(out, outline(bd, 10, (255, 255, 255, 220)))
    out = Image.alpha_composite(out, outline(sh, 10, (255, 255, 255, 200)))
    out = Image.alpha_composite(out, fill_mask(rune_mask(cy=700, r=154, width=56), grad(SKY, TEAL)))
    return out


def c09_metallic():
    """金属拉丝：深翠金属渐变 + 斜向高光带 + 冰蓝蓝牙"""
    sh = shackle_mask(ro=294, ri=182, cy=388, leg=116)
    bd = body_mask("rounded", (102, 452, 922, 950), radius=140)
    m = union(sh, bd)
    out = shadow(blank(), m, dy=24, blur=26, color=(0, 50, 40, 90))
    metal = grad((168, 246, 206), (0, 128, 92), diag=True)
    out = compose(bd, rune_mask(cy=702, r=158, width=56), metal, (232, 252, 255), sh, grad((210, 250, 230), (10, 140, 100), diag=True))
    # 斜切高光
    hl = Image.new("L", (S, S), 0)
    ImageDraw.Draw(hl).polygon([(L(120), L(520)), (L(500), L(452)), (L(660), L(452)), (L(180), L(700))], fill=110)
    out = Image.alpha_composite(out, fill_mask(Image.composite(hl, Image.new("L", (S, S), 0), bd), (255, 255, 255, 65)))
    return out


def c10_duotone():
    """双色撞色：深翠锁梁 + 薄荷锁身 + 亮青蓝牙"""
    sh = shackle_mask(ro=300, ri=190, cy=384, leg=120)
    bd = body_mask("rounded", (100, 452, 924, 952), radius=152)
    out = compose(bd, rune_mask(cy=704, r=158, width=60), MINT, TEAL, sh, GREEN_D)
    return out


def c11_neon():
    """霓虹发光：深色圆角底 + 荧光绿发光锁 + 青色蓝牙"""
    out = fill_mask(round_bg(DARK, inset=16, radius=224), DARK)
    sh = shackle_mask(ro=286, ri=190, cy=388, leg=112)
    bd = body_mask("rounded", (114, 460, 910, 940), radius=140)
    m = union(sh, bd)
    glow = fill_mask(m, (16, 245, 160, 180)).filter(ImageFilter.GaussianBlur(L(36)))
    out = Image.alpha_composite(out, glow)
    out = Image.alpha_composite(out, outline(m, 22, (120, 255, 200, 255)))
    rg = fill_mask(rune_mask(cy=700, r=150, width=52), (80, 240, 255, 210)).filter(ImageFilter.GaussianBlur(L(20)))
    out = Image.alpha_composite(out, rg)
    out = Image.alpha_composite(out, fill_mask(rune_mask(cy=700, r=150, width=48), (170, 250, 255, 255)))
    return out


def c12_faceted():
    """宝石切面：低多边形多面绿调 + 白色蓝牙"""
    sh = shackle_mask(ro=292, ri=184, cy=386, leg=116)
    bd = body_mask("squircle", (104, 450, 920, 952))
    out = blank()
    out = compose(bd, rune_mask(cy=704, r=156, width=56), (8, 164, 110), WHITE, sh, (20, 196, 132))
    # 切面叠加
    facets = [
        ([(104, 560), (512, 450), (512, 700), (104, 760)], (110, 240, 178, 140)),
        ([(512, 450), (920, 560), (920, 760), (512, 700)], (0, 140, 96, 120)),
        ([(104, 760), (512, 700), (512, 952), (160, 952)], (24, 190, 128, 90)),
        ([(512, 700), (920, 760), (864, 952), (512, 952)], (0, 120, 84, 110)),
    ]
    for pts, col in facets:
        f = Image.new("L", (S, S), 0)
        ImageDraw.Draw(f).polygon([(L(x), L(y)) for x, y in pts], fill=255)
        f = Image.composite(f, Image.new("L", (S, S), 0), bd)
        out = Image.alpha_composite(out, fill_mask(f, col))
    return Image.alpha_composite(out, fill_mask(rune_mask(cy=704, r=156, width=56), WHITE))


def c13_paper():
    """纸艺叠层：两层错位锁形 + 柔和投影 + 青绿蓝牙"""
    sh = shackle_mask(ro=292, ri=186, cy=386, leg=114)
    bd = body_mask("rounded", (104, 452, 920, 948), radius=140)
    m = union(sh, bd)
    out = shadow(blank(), m, dx=-18, dy=34, blur=28, color=(0, 90, 60, 60))
    back = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    back.alpha_composite(fill_mask(m, (128, 222, 184, 255)), (int(L(-62)), int(L(-48))))
    out = Image.alpha_composite(out, back)
    out = shadow(out, m, dx=0, dy=14, blur=12, color=(0, 80, 55, 70))
    return compose(bd, rune_mask(cy=700, r=154, width=56), (40, 196, 138), (224, 255, 248), sh, (22, 172, 118))


def c14_fluid():
    """流体渐变：柔和超椭圆轮廓 + 蓝绿渐变蓝牙"""
    sh = shackle_mask(ro=282, ri=182, cy=382, leg=112)
    bd = body_mask("squircle", (96, 442, 928, 956))
    m = union(sh, bd)
    out = shadow(blank(), m, dy=26, blur=30, color=(0, 120, 100, 60))
    g = grad((124, 244, 200), (0, 178, 148), diag=True)
    rg = grad((255, 255, 255), (180, 245, 255), diag=True)
    return compose(bd, rune_mask(cy=702, r=160, width=58), g, rg, sh, grad((90, 230, 190), (0, 160, 130)))


def c15_emblem():
    """圆形印章：绿底圆盘 + 白色锁形 + 深绿蓝牙镂空"""
    disc = circle_bg(GREEN, inset=24)
    out = fill_mask(disc, grad((86, 232, 162), (0, 158, 106)))
    sh = shackle_mask(ro=248, ri=160, cy=392, leg=104)
    bd = body_mask("rounded", (150, 456, 874, 906), radius=118)
    out = Image.alpha_composite(out, compose(bd, rune_mask(cy=684, r=136, width=52), WHITE, GREEN_D, sh, WHITE))
    # 内圈细线
    ring = Image.new("L", (S, S), 0)
    ImageDraw.Draw(ring).ellipse([L(56), L(56), L(U - 56), L(U - 56)], outline=255, width=int(L(8)))
    out = Image.alpha_composite(out, fill_mask(ring, (255, 255, 255, 140)))
    return out


def c16_enamel():
    """珐琅徽章：深绿金属描边 + 薄荷珐琅锁面 + 青蓝蓝牙"""
    sh = shackle_mask(ro=292, ri=184, cy=386, leg=114)
    bd = body_mask("squircle", (104, 452, 920, 948))
    m = union(sh, bd)
    out = shadow(blank(), m, dy=22, blur=24, color=(0, 60, 40, 80))
    out = Image.alpha_composite(out, outline(m, 26, (4, 110, 78, 255)))
    out = compose(bd, rune_mask(cy=700, r=154, width=56), grad((130, 240, 190), (20, 186, 132)), SKY, sh, (16, 170, 118))
    # 内缘亮线
    inner = Image.new("L", (S, S), 0)
    ImageDraw.Draw(inner).rounded_rectangle([L(132), L(480), L(892), L(920)], radius=L(100), outline=255, width=int(L(8)))
    out = Image.alpha_composite(out, fill_mask(Image.composite(inner, Image.new("L", (S, S), 0), bd), (255, 255, 255, 160)))
    return out


CONCEPTS = [
    ("01", "classic-flat", "经典扁平", "圆润挂锁 + 纯白蓝牙，干净利落", c01_flat),
    ("02", "soft-gradient", "柔光渐变", "细锁梁 + 顶部高光 + 青白蓝牙", c02_soft_gradient),
    ("03", "monoline", "线性描边", "无填充细线，通透轻盈", c03_monoline),
    ("04", "chunky-capsule", "饱满胶囊", "胖锁身 + 粗短锁梁 + 亮青蓝牙", c04_chunky),
    ("05", "shield-badge", "盾形徽章", "盾形锁身，安全感更强", c05_shield),
    ("06", "soft-3d", "柔光立体", "柔和投影与高光，内凹蓝牙", c06_soft3d),
    ("07", "isometric", "等距 2.5D", "带厚度侧面，立体层次", c07_isometric),
    ("08", "glass", "玻璃拟态", "半透明磨砂 + 高光边 + 青色蓝牙", c08_glass),
    ("09", "metallic", "金属拉丝", "深翠金属 + 斜切高光 + 冰蓝蓝牙", c09_metallic),
    ("10", "duotone", "双色撞色", "深翠锁梁 + 薄荷锁身 + 亮青蓝牙", c10_duotone),
    ("11", "neon", "霓虹发光", "深色底 + 荧光绿锁 + 青光蓝牙", c11_neon),
    ("12", "faceted", "宝石切面", "低多边形切面，几何感", c12_faceted),
    ("13", "paper-layer", "纸艺叠层", "双层错位 + 柔和投影", c13_paper),
    ("14", "fluid", "流体渐变", "柔和轮廓 + 蓝绿渐变蓝牙", c14_fluid),
    ("15", "emblem", "圆形印章", "绿底圆盘 + 白锁 + 深绿蓝牙", c15_emblem),
    ("16", "enamel", "珐琅徽章", "深绿描边 + 薄荷珐琅 + 青蓝蓝牙", c16_enamel),
]


def overview(imgs, dark=False):
    cols, cw, ch = 4, 320, 366
    rows = 4
    canv = Image.new("RGB", (cols * cw + 40, rows * ch + 40), (24, 28, 38) if dark else (238, 241, 247))
    d = ImageDraw.Draw(canv)
    fb, fr = ImageFont.truetype(FONT_B, 17), ImageFont.truetype(FONT_R, 13)
    fg = (240, 244, 250) if dark else (17, 24, 39)
    fs = (160, 170, 185) if dark else (107, 114, 128)
    for idx, (num, slug, title, desc, fn) in enumerate(CONCEPTS):
        r, c = divmod(idx, cols)
        x, y = 20 + c * cw, 20 + r * ch
        tile = Image.new("RGB", (cw - 16, ch - 16), (40, 46, 60) if dark else (255, 255, 255))
        canv.paste(tile, (x, y))
        tile_im = imgs[slug].resize((196, 196), Image.LANCZOS)
        canv.paste(tile_im, (x + (cw - 16 - 196) // 2, y + 14), tile_im)
        d.text((x + 14, y + 220), num + "  " + title, font=fb, fill=fg)
        d.text((x + 14, y + 250), desc, font=fr, fill=fs)
    out = os.path.join(OUT, "overview-dark.png" if dark else "overview.png")
    canv.save(out)
    return out


def main():
    os.makedirs(OUT, exist_ok=True)
    imgs = {}
    for num, slug, title, desc, fn in CONCEPTS:
        imgs[slug] = finish(fn(), slug)
    overview(imgs, False)
    overview(imgs, True)
    print("ok ->", OUT, len(CONCEPTS), "concepts")


if __name__ == "__main__":
    main()
