# 生成启动器图标：龙猫蓝圆角方块 + 居中 nabla(∇) 算子（LaTeX 风格衬线数学字体）
from PIL import Image, ImageDraw, ImageFont, ImageFilter

SIZE = 512
RADIUS = 104          # 圆角半径（512 画布下约 20%）
BG = (75, 110, 140, 255)      # 龙猫蓝 #4B6E8C
BG_TOP = (92, 126, 154, 255)   # 顶部略亮，做一点柔和渐变
FG = (255, 255, 255, 255)      # 算子白色
SHADOW = (28, 52, 74, 120)     # 算子下方柔和投影

FONT_PATH = "/c/Windows/Fonts/cambria.ttc"  # Cambria（衬线，含 ∇，最接近 LaTeX 数学字体观感）

def rounded_square(size, radius, top, bottom):
    """竖直渐变的圆角方块，圆角外透明。"""
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    # 渐变：逐行混合 top->bottom
    for y in range(size):
        t = y / (size - 1)
        col = tuple(int(top[i] + (bottom[i] - top[i]) * t) for i in range(3)) + (255,)
        d.line([(0, y), (size, y)], fill=col)
    # 抠出圆角：用白色圆角方块做蒙版，四角透明
    mask = Image.new("L", (size, size), 0)
    md = ImageDraw.Draw(mask)
    md.rounded_rectangle([0, 0, size, size], radius=radius, fill=255)
    img.putalpha(mask)
    return img

def draw_nabla(size):
    """白色 ∇，带柔和投影，居中。"""
    font = ImageFont.truetype(FONT_PATH, int(size * 0.62))
    # 先画投影
    shadow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    sd = ImageDraw.Draw(shadow)
    sb = sd.textbbox((0, 0), "∇", font=font)
    sx = (size - (sb[2] - sb[0])) / 2 - sb[0]
    sy = (size - (sb[3] - sb[1])) / 2 - sb[1] + size * 0.02
    sd.text((sx, sy), "∇", font=font, fill=SHADOW)
    shadow = shadow.filter(ImageFilter.GaussianBlur(size * 0.012))
    # 主体
    main = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    md = ImageDraw.Draw(main)
    mb = md.textbbox((0, 0), "∇", font=font)
    mx = (size - (mb[2] - mb[0])) / 2 - mb[0]
    my = (size - (mb[3] - mb[1])) / 2 - mb[1]
    md.text((mx, my), "∇", font=font, fill=FG)
    out = Image.alpha_composite(shadow, main)
    return out

base = rounded_square(SIZE, RADIUS, BG_TOP, BG)
glyph = draw_nabla(SIZE)
final = Image.alpha_composite(base, glyph)

# 生成多分辨率 .ico（Windows 会按需要取用）
sizes = [(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)]
scaled = [final.resize(s, Image.LANCZOS) for s in sizes]
out_path = "Sts2Launcher.ico"
final.save(out_path, sizes=sizes)
print("saved", out_path, "with sizes", sizes)
