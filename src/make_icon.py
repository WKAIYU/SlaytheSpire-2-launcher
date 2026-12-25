# -*- coding: utf-8 -*-
"""生成启动器图标：深灰黑底 + 白色塔形符号。
符号直接从旧图标里取（保持品牌一致），只重做底色。
用法：python make_icon.py
"""
import os
from PIL import Image, ImageDraw, ImageFilter

HERE = os.path.dirname(os.path.abspath(__file__))
# 符号来源固定用这张纯黑底旧图标（白符号在黑底上，蒙版最干净），不要用生成结果当输入
SRC = os.path.join(HERE, 'icon_glyph_src.ico')
OUT = os.path.join(HERE, 'Sts2Launcher.ico')
S = 256
MARGIN = 8
RADIUS = 54

# 1) 从旧图标取白色符号的 alpha 蒙版
old = Image.open(SRC).convert('RGBA').resize((S, S), Image.LANCZOS)
gray = old.convert('L')
# 纯黑底 → 0，白色符号 → 255；阈值化后稍微羽化，保留抗锯齿
mask = gray.point(lambda v: 255 if v > 90 else int(v * 2.8) if v > 20 else 0)
mask = mask.filter(ImageFilter.GaussianBlur(0.6))

# 2) 深灰黑圆角底：上浅下深的竖向渐变
bg = Image.new('RGBA', (S, S), (0, 0, 0, 0))
top = (70, 70, 78)      # #46464E 深灰
bottom = (28, 28, 33)   # #1C1C21 近黑
strip = Image.new('RGB', (1, S))
for y in range(S):
    t = y / (S - 1)
    strip.putpixel((0, y), (
        int(top[0] + (bottom[0] - top[0]) * t),
        int(top[1] + (bottom[1] - top[1]) * t),
        int(top[2] + (bottom[2] - top[2]) * t),
    ))
grad = strip.resize((S, S))

# 圆角遮罩
shape = Image.new('L', (S, S), 0)
ImageDraw.Draw(shape).rounded_rectangle(
    [MARGIN, MARGIN, S - 1 - MARGIN, S - 1 - MARGIN], radius=RADIUS, fill=255)
bg.paste(grad, (0, 0), shape)

# 顶部 1px 高光，让圆角有厚度感（深色底容易糊成一团）
hi = Image.new('RGBA', (S, S), (0, 0, 0, 0))
ImageDraw.Draw(hi).rounded_rectangle(
    [MARGIN, MARGIN, S - 1 - MARGIN, S - 1 - MARGIN], radius=RADIUS,
    outline=(255, 255, 255, 26), width=1)
bg = Image.alpha_composite(bg, hi)

# 3) 把白色符号叠上去
glyph = Image.new('RGBA', (S, S), (255, 255, 255, 0))
glyph.putalpha(mask)
glyph = Image.composite(Image.new('RGBA', (S, S), (255, 255, 255, 255)), glyph, mask)
final = Image.alpha_composite(bg, glyph)

final.save(OUT, format='ICO',
           sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)])
final.save(os.path.join(os.path.dirname(OUT), '_icon_preview.png'))
print('written', OUT, os.path.getsize(OUT), 'bytes')
