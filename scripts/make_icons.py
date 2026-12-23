"""生成 BtUnlock 图标：去掉外框的大号挂锁剪影（锁身内嵌蓝牙符文），颜色更鲜亮。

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
from PIL import Image, ImageDraw

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "src", "BtUnlock.App", "Assets")

# 1024 设计稿坐标系
U = 1024.0

# 静态状态色板：绿（正常/在场）、蓝（检测中/信息）、黄（检测关闭）、红（异常/缺失）、灰（兼容保留）
PALETTES = {
    "green": ((104, 246, 152), (0, 190, 106)),
    "blue":  ((104, 176, 255), (20, 110, 240)),
    "amber": ((255, 214, 122), (245, 158, 11)),
    "red":   ((255, 145, 145), (239, 68, 68)),
    "gray":  ((176, 188, 204), (100, 116, 139)),
}
MAIN_PALETTE = "green"


def lerp(a, b, t):
    return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(3))


def gradient_image(w, c1, c2):
    """竖直渐变：顶亮底深"""
    g = Image.new("RGB", (8, w), c1)
    d = ImageDraw.Draw(g)
    for y in range(w):
        d.line([(0, y), (8, y)], fill=lerp(c1, c2, y / max(1, w - 1)))
    return g.resize((w, w), Image.BICUBIC)


def stroke(draw, pts, width):
    draw.line(pts, fill=255, width=int(round(width)), joint="curve")
    r = width / 2.0
    for x, y in pts:
        draw.ellipse([x - r, y - r, x + r, y + r], fill=255)


def lock_masks(w, rune_w):
    """挂锁剪影蒙版（无外框），几乎撑满整个画布；返回 (锁身蒙版, 符文蒙版)"""
    s = w / U
    m = Image.new("L", (w, w), 0)
    d = ImageDraw.Draw(m)

    # 锁梁：粗圆环 + 两条直腿
    cx = 512 * s
    cy_top = 392 * s
    ro, ri = 300 * s, 172 * s
    d.ellipse([cx - ro, cy_top - ro, cx + ro, cy_top + ro], fill=255)
    d.rectangle([cx - ro, cy_top, cx - ri, cy_top + 120 * s], fill=255)
    d.rectangle([cx + ri, cy_top, cx + ro, cy_top + 120 * s], fill=255)
    d.ellipse([cx - ri, cy_top - ri, cx + ri, cy_top + ri], fill=0)
    d.rectangle([cx - ri, cy_top - 2, cx + ri, cy_top + 120 * s], fill=0)

    # 锁身（大圆角矩形，撑满宽度）
    d.rounded_rectangle([96 * s, 452 * s, 928 * s, 960 * s], radius=150 * s, fill=255)

    # 锁身里挖出蓝牙符文
    rm = Image.new("L", (w, w), 0)
    rd = ImageDraw.Draw(rm)
    rcx, rcy = 512 * s, 706 * s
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


def render(size, palette=MAIN_PALETTE):
    ss = 4 if size >= 48 else 8
    w = size * ss
    c1, c2 = PALETTES[palette]

    # 小尺寸加粗符文，保证可读
    rune_w = max(54.0, 1.9 * (U / size))
    rune_w = min(rune_w, 120.0)

    lm, rm = lock_masks(w, rune_w)

    # 挂锁着色（鲜亮渐变）
    grad = gradient_image(w, c1, c2).convert("RGBA")
    img = Image.new("RGBA", (w, w), (0, 0, 0, 0))
    img.paste(grad, (0, 0), lm)

    # 锁身内白色蓝牙符文
    white = Image.new("RGBA", (w, w), (255, 255, 255, 255))
    img = Image.composite(white, img, rm)
    # 挖掉符文后锁身不透明区域保持在 lm 内（rm 只在锁身内）
    return img.resize((size, size), Image.LANCZOS)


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
    # 浅色/深色背景对比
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
    # 托盘四态（另附兼容灰）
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
