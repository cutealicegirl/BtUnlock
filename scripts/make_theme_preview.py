"""生成 12 套全局主题（00 原生 + 11 位蓝牙娘）的校验预览图（直接从 AppThemes.cs 解析配色，保证与程序一致）。

输出：scripts/theme-preview.png
每个主题卡片展示：编号与名称、形象头像、主色 / 页面底色 / 卡片色 / 文字色 / 侧栏色 以及字体栈。
"""
import os
import re

from PIL import Image, ImageDraw, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SRC = os.path.join(ROOT, "src", "BtUnlock.App", "Models", "AppThemes.cs")
AVATAR = os.path.join(ROOT, "src", "BtUnlock.App", "Assets", "avatar")
OUT = os.path.join(ROOT, "scripts", "theme-preview.png")

NAMES = {
    "00": ("阿布 · 原初青锁", "青锁绿 · 微软雅黑 · 四色状态图标"),
    "01": ("露米 · 薄荷清风", "薄荷绿 · 微软雅黑"),
    "02": ("桃奈 · 樱花微甜", "樱粉 · 微软雅黑"),
    "03": ("雪音 · 冰蓝极光", "冰蓝 · 微软雅黑"),
    "04": ("蜜柑 · 蜜糖元气", "蜜金 · 微软雅黑"),
    "05": ("霓可 · 夜紫霓虹（默认）", "夜紫 · 微软雅黑"),
    "06": ("琴音 · 墨玉和风", "墨绿 · 楷体"),
    "07": ("芽芽 · 奶白软萌", "软薄荷 · 幼圆"),
    "08": ("艾莉娅 · 森野精灵", "森林绿 · 微软雅黑"),
    "09": ("玛可 · 马卡龙糖", "草莓粉 · 幼圆"),
    "10": ("葵 · 星蓝学院", "藏蓝 · 等线"),
    "11": ("璃夏 · 珊瑚夏风", "珊瑚橘 · 微软雅黑"),
}


def parse_themes():
    text = open(SRC, encoding="utf-8").read()
    blocks = re.findall(r'new\("(\d\d)",(.*?)\)', text, re.S)
    out = []
    for tid, body in blocks:
        props = dict(re.findall(r'(\w+):\s*"([^"]+)"', body))
        out.append((tid, props))
    return out


def font(path, size):
    return ImageFont.truetype(path, size)


def main():
    themes = parse_themes()
    assert len(themes) == 12, len(themes)
    FB = "C:/Windows/Fonts/msyhbd.ttc"
    FR = "C:/Windows/Fonts/msyh.ttc"

    W, H = 1500, 620
    canv = Image.new("RGB", (W, H), (238, 241, 247))
    d = ImageDraw.Draw(canv)
    d.text((24, 14), "BtUnlock 6.0.1 · 12 套全局主题（00 原生 + 11 位蓝牙娘）（默认 05 霓可 · 夜紫霓虹）", font=font(FB, 20), fill=(17, 24, 39))

    cw, ch = 228, 250
    for i, (tid, p) in enumerate(themes):
        r, c = divmod(i, 6)
        x = 24 + c * (cw + 16)
        y = 62 + r * (ch + 16)
        # 主题卡片：以主题底色铺底、卡片面作内层，主色描边（模拟应用内观感）
        d.rounded_rectangle([x, y, x + cw, y + ch], radius=14, fill=p["Bg"], outline=p["Accent"], width=2)
        inner = [x + 10, y + 10, x + cw - 10, y + 10 + 210]
        d.rounded_rectangle(inner, radius=10, fill=p["Card"], outline=p["Border"])
        # 头像
        av = Image.open(os.path.join(AVATAR, "avatar-%s.png" % tid)).convert("RGBA").resize((64, 64), Image.LANCZOS)
        canv.paste(av, (x + 18, y + 22), av)
        # 名称与字体
        d.text((x + 90, y + 26), "No." + tid, font=font(FR, 11), fill=p["TextSub"])
        d.text((x + 90, y + 42), NAMES[tid][0], font=font(FB, 14), fill=p["TextMain"])
        d.text((x + 90, y + 64), NAMES[tid][1], font=font(FR, 10), fill=p["TextSub"])
        # 模拟主按钮 + 次按钮
        d.rounded_rectangle([x + 18, y + 100, x + 96, y + 124], radius=7, fill=p["Accent"])
        d.text((x + 32, y + 105), "主操作", font=font(FB, 11), fill=(255, 255, 255))
        d.rounded_rectangle([x + 104, y + 100, x + 186, y + 124], radius=7, fill=p["SecondaryBg"], outline=p["Border"])
        d.text((x + 122, y + 105), "次操作", font=font(FR, 11), fill=p["SecondaryFg"])
        # 色板圆点
        sw = [("Accent", "主色"), ("Bg", "底"), ("Card", "卡"), ("SidebarBg", "侧栏"), ("TextMain", "文字")]
        sx = x + 18
        for key, lab in sw:
            hexc = p[key]
            rgb = tuple(int(hexc[i:i + 2], 16) for i in (1, 3, 5))
            d.ellipse([sx, y + 138, sx + 26, y + 164], fill=rgb, outline=(203, 213, 225))
            d.text((sx + 1, y + 168), lab, font=font(FR, 9), fill=p["TextSub"])
            d.text((sx + 1, y + 182), hexc.upper(), font=font(FR, 7), fill=p["TextSub"])
            sx += 38
        # 侧栏色条示例
        d.rounded_rectangle([x + 18, y + 198, x + cw - 18, y + 210], radius=5, fill=p["SideChipBg"], outline=p["Border"])
        d.rectangle([x + 24, y + 201, x + 27, y + 207], fill=p["SideTipAccent"])
        d.text((x + 34, y + 199), "侧栏强调", font=font(FR, 9), fill=p["SideTipAccent"])

    canv.save(OUT)
    print("ok ->", OUT)


if __name__ == "__main__":
    main()
