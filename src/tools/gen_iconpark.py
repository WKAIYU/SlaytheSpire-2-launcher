# -*- coding: utf-8 -*-
"""把 IconPark 的线性图标转成 WPF 用的 Geometry 资源（Themes/Icons.xaml）。

IconPark 官方源文件在 GitHub，本机访问不了，所以从 npm 包 @icon-park/svg 取：
每个图标是一个 JS 模块，里面拼出一段 SVG 字符串，由 <path> / <rect> / <circle> 组成。
这里把三种元素统一转成路径数据（rect 带圆角、circle 转两段圆弧），
再把同一图标的所有描边路径合并成一条 Geometry。

用法：
    python tools/gen_iconpark.py            # 用缓存，缺的从 unpkg 下
    python tools/gen_iconpark.py --refresh  # 强制重下

改图标：编辑下面的 ICONS 列表（写 @icon-park/svg 的模块名），重跑即可。
注意：WPF 的 Path.Stretch 只缩放几何、不缩放描边，所以 XAML 里每个使用点的
StrokeThickness 要按「显示尺寸 ÷ 12」写（IconPark 的比例是 48 画布 4 单位）。
"""
import os
import re
import sys
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
CACHE = os.path.join(HERE, "ip_cache")
OUT = os.path.join(HERE, "..", "Themes", "Icons.xaml")
BASE = "https://unpkg.com/@icon-park/svg@1.4.2/lib/icons/{}.js"

# 需要哪些图标就往这里加（模块名 → 生成 Ip<模块名> 资源）
ICONS = [
    "Download", "Edit", "Up", "Down", "Delete", "Plus", "Right", "Left",
    "Minus", "Square", "Copy", "Close", "Gamepad", "Monitor", "GridFour",
    "Protect", "Shield", "ChartLine", "Folder", "History", "Play", "Search",
    "Refresh", "Caution", "Check", "Info", "Upload", "Lock",
]

TAG = re.compile(r"<(path|rect|circle|ellipse|line|polyline|polygon)\b([^>]*)/>", re.S)
ATTR = re.compile(r'([\w-]+)="([^"]*)"')


def fetch(name, refresh):
    os.makedirs(CACHE, exist_ok=True)
    p = os.path.join(CACHE, name + ".js")
    if refresh or not os.path.exists(p):
        with urllib.request.urlopen(BASE.format(name), timeout=30) as r:
            open(p, "wb").write(r.read())
    return open(p, encoding="utf-8").read()


def attrs(raw):
    return {k: v for k, v in ATTR.findall(raw)}


def num(d, key, default=0.0):
    try:
        return float(d.get(key, default))
    except ValueError:
        return default


def rect_path(a):
    x, y, w, h = num(a, "x"), num(a, "y"), num(a, "width"), num(a, "height")
    rx = num(a, "rx") or num(a, "ry")
    ry = num(a, "ry") or rx
    if rx <= 0 and ry <= 0:
        return "M%s %sH%sV%sH%sZ" % (x, y, x + w, y + h, x)
    rx, ry = min(rx, w / 2), min(ry, h / 2)
    return ("M%s %sH%sA%s %s 0 0 1 %s %sV%sA%s %s 0 0 1 %s %sH%s"
            "A%s %s 0 0 1 %s %sV%sA%s %s 0 0 1 %s %sZ") % (
        x + rx, y, x + w - rx, rx, ry, x + w, y + ry, y + h - ry,
        rx, ry, x + w - rx, y + h, x + rx, rx, ry, x, y + h - ry,
        y + ry, rx, ry, x + rx, y)


def circle_path(a):
    cx, cy, r = num(a, "cx"), num(a, "cy"), num(a, "r")
    return "M%s %sA%s %s 0 1 0 %s %sA%s %s 0 1 0 %s %sZ" % (
        cx - r, cy, r, r, cx + r, cy, r, r, cx - r, cy)


def ellipse_path(a):
    cx, cy, rx, ry = num(a, "cx"), num(a, "cy"), num(a, "rx"), num(a, "ry")
    return "M%s %sA%s %s 0 1 0 %s %sA%s %s 0 1 0 %s %sZ" % (
        cx - rx, cy, rx, ry, cx + rx, cy, rx, ry, cx - rx, cy)


def line_path(a):
    return "M%s %sL%s %s" % (num(a, "x1"), num(a, "y1"), num(a, "x2"), num(a, "y2"))


def poly_path(a, close):
    pts = re.findall(r"-?[\d.]+", a.get("points", ""))
    if len(pts) < 4:
        return ""
    out = ["M%s %s" % (pts[0], pts[1])]
    for i in range(2, len(pts) - 1, 2):
        out.append("L%s %s" % (pts[i], pts[i + 1]))
    return " ".join(out) + ("Z" if close else "")


def convert(name, refresh):
    js = fetch(name, refresh)
    stroke, fill = [], []
    for m in TAG.finditer(js):
        tag, raw = m.group(1), m.group(2)
        a = attrs(raw)
        if tag == "path":
            d = a.get("d", "")
        elif tag == "rect":
            d = rect_path(a)
        elif tag == "circle":
            d = circle_path(a)
        elif tag == "ellipse":
            d = ellipse_path(a)
        elif tag == "line":
            d = line_path(a)
        else:
            d = poly_path(a, tag == "polygon")
        if not d or d.strip() == "M48 0H0V48H48V0Z":
            continue                      # 画布底框，双色主题才用，线性主题丢掉
        if "stroke=" in raw:
            stroke.append(d)
        else:
            fill.append((d, tag, a))
    return stroke, fill


HEAD = '''<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">

    <!--
        IconPark 线性主题图标（https://github.com/bytedance/IconPark，Apache-2.0）。
        原始 SVG 是 48×48 画布、stroke-width 4、圆头圆角；IconPark 的图标由
        path / rect / circle 混合组成，tools/gen_iconpark.py 已统一转成路径数据
        并合并成一条 Geometry（子路径共用一套描边参数）。

        注意：WPF 的 Path.Stretch 只缩放几何、不缩放描边，所以每个使用点的
        StrokeThickness 要按「显示尺寸 ÷ 12」写（IconPark 的比例是 48 画布 4 单位）。

        换图标：改 tools/gen_iconpark.py 的 ICONS 列表重跑，
        资源名规则是 Ip + @icon-park/svg 的模块名（Download → IpDownload）。
    -->
'''


def main():
    refresh = "--refresh" in sys.argv
    rows, extras = [], []
    for name in ICONS:
        stroke, fill = convert(name, refresh)
        if stroke:
            rows.append(("Ip" + name, " ".join(stroke)))
        for d, tag, a in fill:
            if tag == "circle" and num(a, "r") <= 3:
                continue                  # 小圆点装饰，线性主题下看不见
            extras.append(("Ip" + name + "Fill", d))

    out = [HEAD]
    for k, d in rows:
        out.append('    <Geometry x:Key="%s">%s</Geometry>\n' % (k, re.sub(r"\s+", " ", d).strip()))
    for k, d in extras:
        out.append('    <Geometry x:Key="%s">%s</Geometry>\n' % (k, re.sub(r"\s+", " ", d).strip()))
    out.append("</ResourceDictionary>\n")
    open(OUT, "w", encoding="utf-8").write("".join(out))
    print("wrote %s：%d 个图标%s" % (os.path.normpath(OUT), len(rows),
                                     "，另有 %d 个填充几何" % len(extras) if extras else ""))


if __name__ == "__main__":
    main()
