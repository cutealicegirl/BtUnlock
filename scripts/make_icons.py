"""生成 BtUnlock 原生主题图标：圆角底板 + 圆角挂锁剪影（锁身内嵌蓝牙符文）。

与娘化头像统一为圆角方形外形、细白内描边，且预乘 Alpha 缩放避免暗边；
托盘四态通过整枚锁的颜色切换（蓝/绿/黄/红），不叠加状态圆点。

输出：
  src/BtUnlock.App/Assets/app.ico        （16..256 多尺寸，exe/窗口/任务栏图标）
  src/BtUnlock.App/Assets/app.png        （512 预览/界面 logo）
  src/BtUnlock.App/Assets/tray-blue.ico
  src/BtUnlock.App/Assets/tray-green.ico
  src/BtUnlock.App/Assets/tray-amber.ico
  src/BtUnlock.App/Assets/tray-red.ico
  src/BtUnlock.App/Assets/tray-gray.ico
  scripts/icon-preview.png               （检查用小样拼图）
"""
import os

from PIL import Image, ImageChops, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "src", "BtUnlock.App", "Assets")

# 1024 设计稿坐标系
U = 1024.0
TILE_RADIUS = 0.22
RING_RATIO = 0.016
RING_ALPHA = 200

# 静态状态色板：绿（正常/在场）、蓝（检测中/信息）、黄（检测关闭）、红（异常/缺失）、灰（兼容保留）
# 每项：(锁顶色, 锁底色, 圆角底板顶色, 圆角底板底色)
PALETTES = {
    "green": ((104, 246, 152), (0, 190, 106), (240, 253, 246), (214, 245, 230)),
    "blue":  ((104, 176, 255), (20, 110, 240), (238, 246, 255), (214, 232, 254)),
    "amber": ((255, 214, 122), (245, 158, 11), (255, 250, 238), (254, 238, 210)),
    "red":   ((255, 145, 145), (239, 68, 68), (255, 243, 243), (254, 224, 224)),
    "gray":  ((176, 188, 204), (100, 116, 139), (246, 248, 251), (228, 233, 240)),
}
MAIN_PALETTE = "green"


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(3))


def stroke(draw, pts, width):
    draw.line(pts, fill=255, width=int(round(width)), joint="curve")
    r = width / 2.0
    for x, y in pts:
        draw.ellipse([x - r, y - r, x + r, y + r], fill=255)


def premultiplied_resize(img, size, resample=Image.LANCZOS):
    """预乘 Alpha 后缩放，消除透明边缘产生的灰黑光晕。"""
    r, g, b, a = img.split()
    pm = Image.merge("RGBA", (
        ImageChops.multiply(r, a),
        ImageChops.multiply(g, a),
        ImageChops.multiply(b, a),
        a,
    )).resize((size, size), resample)
    pr, pg, pb, pa = pm.split()
    alphas = pa.tobytes()

    def unpremultiply(ch):
        out = bytearray(len(alphas))
        for i, (av, v) in enumerate(zip(alphas, ch.tobytes())):
            out[i] = 0 if av == 0 else min(255, int(v * 255 / av + 0.5))
        return Image.frombytes("L", ch.size, bytes(out))

    return Image.merge("RGBA", (unpremultiply(pr), unpremultiply(pg), unpremultiply(pb), pa))


def lock_masks(w, rune_w, inset=0.76):
    """圆角挂锁剪影蒙版（无外框），按底板比例内缩；返回 (锁身蒙版, 符文蒙版)。"""
    s = w / U * inset
    ox = (w - U * s) / 2.0
    oy = (w - U * s) / 2.0

    def P(x, y):
        return (ox + x * s, oy + y * s)

    m = Image.new("L", (w, w), 0)
    d = ImageDraw.Draw(m)

    # 锁梁：粗圆环 + 两条直腿
    cx, cy_top = ox + 512 * s, oy + 392 * s
    ro, ri = 300 * s, 172 * s
    d.ellipse([cx - ro, cy_top - ro, cx + ro, cy_top + ro], fill=255)
    d.rectangle([cx - ro, cy_top, cx - ri, cy_top + 120 * s], fill=255)
    d.rectangle([cx + ri, cy_top, cx + ro, cy_top + 120 * s], fill=255)
    d.ellipse([cx - ri, cy_top - ri, cx + ri, cy_top + ri], fill=0)
    d.rectangle([cx - ri, cy_top - 2, cx + ri, cy_top + 120 * s], fill=0)

    # 锁身：更饱满的大圆角矩形（圆角半径由 150 提升至 210，风格与其他圆角主题统一）
    l, t, r, b = P(96, 452) + P(928, 960)
    d.rounded_rectangle([l, t, r, b], radius=210 * s, fill=255)

    # 锁身里挖出蓝牙符文
    rm = Image.new("L", (w, w), 0)
    rd = ImageDraw.Draw(rm)
    rcx, rcy = ox + 512 * s, oy + 706 * s
    rs = 172 * s
    pts_vertical = [(rcx, rcy - rs), (rcx, rcy + rs)]
    pts_loops = [
        (rcx, rcy - rs),
        (rcx + 0.66 * rs, rcy - 0.34 * rs),
        (rcx, rcy),
        (rcx + 0.66 * rs, rcy + 0.34 * rs),
        (rcx, rcy + rs),
    ]
    pts_x1 = [(rcx - 0.66 * rs, rcy - 0.44 * rs), (rcx + 0.66 * rs, rcy + 0.44 * rs)]
    pts_x2 = [(rcx - 0.66 * rs, rcy + 0.44 * rs), (rcx + 0.66 * rs, rcy - 0.44 * rs)]
    for pts in (pts_vertical, pts_loops, pts_x1, pts_x2):
        stroke(rd, pts, rune_w * s)

    return m, rm


def render(size, palette=MAIN_PALETTE, inset=0.76):
    ss = 4 if size >= 48 else 8
    w = size * ss
    c1, c2, bg1, bg2 = PALETTES[palette]

    # 小尺寸加粗符文，保证可读
    rune_w = max(54.0, 1.9 * (U / size))
    rune_w = min(rune_w, 120.0)

    # 圆角底板：与娘化头像一致的圆角与细白内描边
    canvas = Image.new("RGBA", (w, w), (0, 0, 0, 0))
    bg = Image.new("RGB", (8, w), bg1)
    bd = ImageDraw.Draw(bg)
    for y in range(w):
        bd.line([(0, y), (8, y)], fill=lerp(bg1, bg2, y / max(1, w - 1)))
    tile_mask = Image.new("L", (w, w), 0)
    ImageDraw.Draw(tile_mask).rounded_rectangle(
        [0, 0, w - 1, w - 1], radius=int(w * TILE_RADIUS), fill=255
    )
    canvas.paste(bg.resize((w, w), Image.BICUBIC).convert("RGBA"), (0, 0), tile_mask)

    lm, rm = lock_masks(w, rune_w, inset)
    grad = Image.new("RGB", (8, w), c1)
    gd = ImageDraw.Draw(grad)
    for y in range(w):
        gd.line([(0, y), (8, y)], fill=lerp(c1, c2, y / max(1, w - 1)))
    lock = Image.new("RGBA", (w, w), (0, 0, 0, 0))
    lock.paste(grad.resize((w, w), Image.BICUBIC).convert("RGBA"), (0, 0), lm)
    lock = Image.composite(Image.new("RGBA", (w, w), (255, 255, 255, 255)), lock, rm)
    canvas.alpha_composite(lock)

    ring = max(1, int(round(w * RING_RATIO)))
    ImageDraw.Draw(canvas).rounded_rectangle(
        [ring // 2, ring // 2, w - 1 - ring // 2, w - 1 - ring // 2],
        radius=max(1, int(w * TILE_RADIUS) - ring // 2),
        outline=(255, 255, 255, RING_ALPHA),
        width=ring,
    )
    return premultiplied_resize(canvas, size)


def save_ico_sizes(palette, sizes, path):
    base_size = max(sizes)
    base = render(base_size, palette)
    others = [render(sz, palette) for sz in sorted(sizes, reverse=True) if sz != base_size]
    tmp = path + ".tmp"
    base.save(tmp, format="ICO", sizes=[(sz, sz) for sz in sizes], append_images=others)
    os.replace(tmp, path)


def main():
    os.makedirs(ASSETS, exist_ok=True)

    # 预览检查图
    prev = os.path.join(ROOT, "scripts", "icon-preview.png")
    canv = Image.new("RGBA", (900, 520), (238, 241, 247, 255))
    for i, bg in enumerate([(238, 241, 247, 255), (24, 28, 38, 255)]):
        box = Image.new("RGBA", (260, 260), bg)
        canv.paste(box, (20 + i * 280, 20))
        big = render(220, MAIN_PALETTE)
        canv.paste(big, (40 + i * 280, 40), big)
    x = 20
    for sz in (128, 64, 48, 32, 24, 16):
        im = render(sz, MAIN_PALETTE)
        canv.paste(im, (x, 310), im)
        x += sz + 16
    tx = 20
    for pal in ("green", "blue", "amber", "red", "gray"):
        im = render(48, pal)
        canv.paste(im, (tx, 440), im)
        tx += 70
    canv.save(prev)

    # app.ico / app.png (main palette: bright green)
    sizes = [256, 128, 64, 48, 40, 32, 24, 20, 16]
    save_ico_sizes(MAIN_PALETTE, sizes, os.path.join(ASSETS, "app.ico"))
    render(512, MAIN_PALETTE).save(os.path.join(ASSETS, "app.png"))

    for pal in ("blue", "green", "amber", "red", "gray"):
        save_ico_sizes(pal, [48, 32, 24, 20, 16], os.path.join(ASSETS, "tray-%s.ico" % pal))

    print("ok ->", ASSETS)


if __name__ == "__main__":
    main()
