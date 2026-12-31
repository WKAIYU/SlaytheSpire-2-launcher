# -*- coding: utf-8 -*-
"""生成安装包图标：沿用启动器的深色圆角方块 + ∇，右下角加一个蓝色「下载/安装」徽标。
输出多尺寸 .ico（16/24/32/48/64/128/256）。"""
import os
from PIL import Image, ImageDraw

S = 1024            # 超采样画布
OUT_ICO = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\installer\StS2Setup.ico"
PREVIEW = r"D:\桌面\sljt2_108814\_ico_setup.png"

ACCENT = (27, 122, 214)     # #1B7AD6，与启动器主题色一致
TOP = (62, 62, 70)          # #3E3E46
BOTTOM = (28, 28, 33)       # #1C1C21


def rounded_mask(size, radius):
    m = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(m)
    d.rounded_rectangle([0, 0, size - 1, size - 1], radius=radius, fill=255)
    return m


def gradient(size, top, bottom):
    g = Image.new("RGB", (1, size))
    for y in range(size):
        t = y / max(1, size - 1)
        g.putpixel((0, y), tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)))
    return g.resize((size, size))


def nabla_mask(size):
    """∇ 的描边形状：外三角填白、内三角挖空。"""
    m = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(m)
    cx = size * 0.465
    top_y = size * 0.205
    bot_y = size * 0.690
    half_top = size * 0.210
    stroke = size * 0.066

    outer = [(cx - half_top, top_y), (cx + half_top, top_y), (cx, bot_y)]
    d.polygon(outer, fill=255)

    # 内三角：按描边宽度向内收，底边也要收
    inner_top = top_y + stroke * 1.35
    inner_bot = bot_y - stroke * 1.55
    inner_half = half_top - stroke * 1.15
    d.polygon([(cx - inner_half, inner_top), (cx + inner_half, inner_top), (cx, inner_bot)], fill=0)
    return m


def arrow_mask(size):
    """下载箭头：竖杆 + 三角箭头。"""
    m = Image.new("L", (size, size), 0)
    d = ImageDraw.Draw(m)
    cx = size / 2
    shaft_w = size * 0.13
    top = size * 0.24
    head_top = size * 0.50
    tip = size * 0.78
    half_head = size * 0.25

    d.rectangle([cx - shaft_w / 2, top, cx + shaft_w / 2, head_top + shaft_w * 0.4], fill=255)
    d.polygon([(cx - half_head, head_top), (cx + half_head, head_top), (cx, tip)], fill=255)
    return m


def main():
    bg = gradient(S, TOP, BOTTOM).convert("RGBA")
    bg.putalpha(rounded_mask(S, int(S * 0.22)))

    # ∇
    glyph = nabla_mask(S)
    white = Image.new("RGBA", (S, S), (255, 255, 255, 255))
    bg = Image.composite(white, bg, glyph)

    # 右下角徽标：白圈 + 蓝底 + 白箭头
    badge_size = int(S * 0.40)
    bx = int(S * 0.945 - badge_size)     # 右下角，留出圆角边距
    by = int(S * 0.945 - badge_size)
    ring = int(S * 0.026)

    badge = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(badge)
    d.ellipse([bx - ring, by - ring, bx + badge_size + ring, by + badge_size + ring],
              fill=(255, 255, 255, 255))
    d.ellipse([bx, by, bx + badge_size, by + badge_size], fill=ACCENT + (255,))

    am = arrow_mask(badge_size)
    arrow = Image.new("RGBA", (badge_size, badge_size), (255, 255, 255, 255))
    badge.paste(arrow, (bx, by), am)

    out = Image.alpha_composite(bg, badge)
    master = out.resize((256, 256), Image.LANCZOS)
    master.save(PREVIEW)

    sizes = [(256, 256), (128, 128), (64, 64), (48, 48), (32, 32), (24, 24), (16, 16)]
    master.save(OUT_ICO, format="ICO", sizes=sizes)
    print("wrote", OUT_ICO, os.path.getsize(OUT_ICO), "bytes; preview", PREVIEW)


if __name__ == "__main__":
    main()
