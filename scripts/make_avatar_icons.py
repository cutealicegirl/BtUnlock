"""生成「蓝牙娘」头像图标资源（10 套可选形象，默认 05）。

输入：bluetooth-girl-concepts/蓝牙娘01..10.png（2048x2048 原始形象稿）
输出：
  src/BtUnlock.App/Assets/avatar/avatar-01..10.png   256x256 圆角头像（透明外角，界面/窗口/托盘选择器使用）
  src/BtUnlock.App/Assets/app.png                    512x512 默认（05）应用图标，供界面 logo 与安装器位图使用
  src/BtUnlock.App/Assets/app.ico                    默认（05）多尺寸 exe/窗口/快捷方式图标
  scripts/avatar-preview.png                         校验用预览（浅/深底 + 多尺寸 + 托盘四态模拟）

只做裁切与圆角处理，不修改人物形象本身；圆角外透明，内缘加一圈极细白色描边，
让深色背景的形象（如 05 夜紫猫耳）在深色任务栏与托盘上仍有清晰轮廓。
"""
import os

from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "bluetooth-girl-concepts")
ASSETS = os.path.join(ROOT, "src", "BtUnlock.App", "Assets")
AVATAR_DIR = os.path.join(ASSETS, "avatar")

IDS = ["%02d" % i for i in range(1, 11)]
DEFAULT_ID = "05"
ICO_SIZES = [256, 128, 64, 48, 40, 32, 24, 20, 16]
RADIUS_RATIO = 0.22
RING_RATIO = 0.016
RING_ALPHA = 200


def source_path(avatar_id):
    return os.path.join(SRC, "蓝牙娘%s.png" % avatar_id)


def rounded_mask(size, ratio=RADIUS_RATIO, ss=4):
    """超采样绘制圆角矩形蒙版，保证小尺寸圆角边缘平滑。"""
    big = size * ss
    m = Image.new("L", (big, big), 0)
    ImageDraw.Draw(m).rounded_rectangle(
        [0, 0, big - 1, big - 1], radius=int(big * ratio), fill=255
    )
    return m.resize((size, size), Image.LANCZOS)


def tile(src_img, size):
    """把方形原图裁成圆角头像：内缘细白描边 + 圆角外透明。"""
    art = src_img.convert("RGB").resize((size, size), Image.LANCZOS).convert("RGBA")
    ss = 4
    big = size * ss
    overlay = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    d = ImageDraw.Draw(overlay)
    w = max(1, int(round(big * RING_RATIO)))
    r = int(big * RADIUS_RATIO)
    d.rounded_rectangle(
        [w // 2, w // 2, big - 1 - w // 2, big - 1 - w // 2],
        radius=max(1, r - w // 2),
        outline=(255, 255, 255, RING_ALPHA),
        width=w,
    )
    overlay = overlay.resize((size, size), Image.LANCZOS)
    art = Image.alpha_composite(art, overlay)
    art.putalpha(rounded_mask(size))
    return art


def save_ico(path, frames):
    """frames: {size: RGBA image}；用最大尺寸作为主帧，其余作为追加帧写入多尺寸 ICO。"""
    sizes = sorted(frames.keys(), reverse=True)
    base = frames[sizes[0]]
    others = [frames[s] for s in sizes[1:]]
    tmp = path + ".tmp"
    base.save(tmp, format="ICO", sizes=[(s, s) for s in sizes], append_images=others)
    os.replace(tmp, path)


def load_sources():
    out = {}
    for aid in IDS:
        p = source_path(aid)
        if not os.path.exists(p):
            raise SystemExit("缺少形象原图: " + p)
        out[aid] = Image.open(p)
    return out


def build_preview(sources, avatar_imgs):
    W, H = 1080, 620
    canv = Image.new("RGB", (W, H), (247, 249, 252))
    d = ImageDraw.Draw(canv)
    FB = "C:/Windows/Fonts/msyhbd.ttc"
    FR = "C:/Windows/Fonts/msyh.ttc"
    f_title = ImageFont.truetype(FB, 18)
    f_small = ImageFont.truetype(FR, 12)

    d.text((20, 12), "蓝牙娘图标资源校验（默认 05）", font=f_title, fill=(17, 24, 39))

    # 第一行：10 个头像（浅底）
    for i, aid in enumerate(IDS):
        im = avatar_imgs[aid].resize((84, 84), Image.LANCZOS)
        x, y = 20 + i * 104, 56
        canv.paste(im, (x, y), im)
        d.text((x + 34, y + 90), aid, font=f_small, fill=(55, 65, 81))

    # 第二行：深色底 10 个头像（观察深底轮廓）
    d.rectangle([0, 170, W, 290], fill=(24, 28, 38))
    for i, aid in enumerate(IDS):
        im = avatar_imgs[aid].resize((84, 84), Image.LANCZOS)
        x, y = 20 + i * 104, 188
        canv.paste(im, (x, y), im)

    # 第三行：05 多尺寸（浅底 + 深底）
    d.text((20, 306), "05 多尺寸（浅底）", font=f_small, fill=(55, 65, 81))
    x = 20
    for sz in (128, 64, 48, 32, 24, 16):
        im = tile(sources[DEFAULT_ID], sz)
        canv.paste(im, (x, 330), im)
        d.text((x, 330 + sz + 4), str(sz), font=f_small, fill=(107, 114, 128))
        x += sz + 26

    d.rectangle([0, 500, W, H], fill=(24, 28, 38))
    d.text((20, 508), "多尺寸 + 托盘四态模拟（深底）", font=f_small, fill=(200, 210, 225))
    x = 20
    for sz in (64, 48, 32, 24, 16):
        im = tile(sources[DEFAULT_ID], sz)
        canv.paste(im, (x, 532), im)
        x += sz + 22

    # 托盘四态模拟：头像 + 右下角状态色圆点
    colors = {"绿 在场": (16, 185, 129), "蓝 检测": (59, 130, 246),
              "黄 关闭": (245, 158, 11), "红 异常": (239, 68, 68)}
    tx = 420
    for label, color in colors.items():
        for sz in (32, 24):
            base = tile(sources[DEFAULT_ID], sz).convert("RGBA")
            ss = 4
            big = sz * ss
            badge = Image.new("RGBA", (big, big), (0, 0, 0, 0))
            bd = ImageDraw.Draw(badge)
            dd = int(big * 0.46)
            bx = big - dd - int(big * 0.02)
            ring = int(big * 0.05)
            bd.ellipse([bx - ring, bx - ring, bx + dd + ring, bx + dd + ring], fill=(255, 255, 255, 255))
            bd.ellipse([bx, bx, bx + dd, bx + dd], fill=(*color, 255))
            badge = badge.resize((sz, sz), Image.LANCZOS)
            out = Image.alpha_composite(base, badge)
            canv.paste(out, (tx, 532 + (32 - sz)), out)
            tx += sz + 8
        d.text((tx - 88, 580), label, font=f_small, fill=(200, 210, 225))

    canv.save(os.path.join(ROOT, "scripts", "avatar-preview.png"))


def main():
    os.makedirs(AVATAR_DIR, exist_ok=True)
    sources = load_sources()

    avatar_imgs = {}
    for aid in IDS:
        im = tile(sources[aid], 256)
        avatar_imgs[aid] = im
        im.save(os.path.join(AVATAR_DIR, "avatar-%s.png" % aid), optimize=True)

    # 默认应用图标 = 05 号形象
    default_src = sources[DEFAULT_ID]
    tile(default_src, 512).save(os.path.join(ASSETS, "app.png"), optimize=True)
    frames = {sz: tile(default_src, sz) for sz in ICO_SIZES}
    save_ico(os.path.join(ASSETS, "app.ico"), frames)

    build_preview(sources, avatar_imgs)
    print("ok ->", AVATAR_DIR, "| default =", DEFAULT_ID)
    for aid in IDS:
        p = os.path.join(AVATAR_DIR, "avatar-%s.png" % aid)
        print(" ", os.path.basename(p), os.path.getsize(p), "bytes")


if __name__ == "__main__":
    main()
