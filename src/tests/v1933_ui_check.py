"""1.9.33 实机验证（UIA + PrintWindow，不动鼠标）：
- 设置侧栏小字已删（沿用）
- 个性化：自定义颜色（RGB 滑动条）实时生效并写入配置；自定义背景预览/清除
- 底部提示栏已删，改为右下角 Toast（颜色 + 图标 + 动画），自动消失
"""
import ctypes
import json
import os
import shutil
import subprocess
import time
from ctypes import wintypes

import uiautomation as auto
from PIL import Image, ImageDraw

auto.SetGlobalSearchTimeout(2)

EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.33\Sts2Launcher.exe"
BASE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox"
ROOT = os.path.join(BASE, "v1933_ui")
SHOTS = os.path.join(BASE, "v1933_shots")

user32 = ctypes.windll.user32
try:
    ctypes.windll.shcore.SetProcessDpiAwareness(2)
except Exception:
    user32.SetProcessDPIAware()
PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


class RECT(ctypes.Structure):
    _fields_ = [("l", ctypes.c_long), ("t", ctypes.c_long), ("r", ctypes.c_long), ("b", ctypes.c_long)]


def grab(hw, path):
    g = ctypes.windll.gdi32
    user32.GetWindowDC.restype = wintypes.HDC
    user32.GetWindowDC.argtypes = [wintypes.HWND]
    user32.ReleaseDC.argtypes = [wintypes.HWND, wintypes.HDC]
    g.CreateCompatibleDC.restype = wintypes.HDC
    g.CreateCompatibleDC.argtypes = [wintypes.HDC]
    g.CreateCompatibleBitmap.restype = wintypes.HBITMAP
    g.CreateCompatibleBitmap.argtypes = [wintypes.HDC, ctypes.c_int, ctypes.c_int]
    g.SelectObject.restype = wintypes.HGDIOBJ
    g.SelectObject.argtypes = [wintypes.HDC, wintypes.HGDIOBJ]
    g.DeleteObject.argtypes = [wintypes.HGDIOBJ]
    g.DeleteDC.argtypes = [wintypes.HDC]
    g.GetDIBits.argtypes = [wintypes.HDC, wintypes.HBITMAP, wintypes.UINT, wintypes.UINT,
                            ctypes.c_void_p, ctypes.c_void_p, wintypes.UINT]
    user32.PrintWindow.argtypes = [wintypes.HWND, wintypes.HDC, wintypes.UINT]
    rc = RECT()
    user32.GetWindowRect(hw, ctypes.byref(rc))
    w, h = rc.r - rc.l, rc.b - rc.t
    hdc = user32.GetWindowDC(hw)
    mem = g.CreateCompatibleDC(hdc)
    bmp = g.CreateCompatibleBitmap(hdc, w, h)
    g.SelectObject(mem, bmp)
    user32.PrintWindow(hw, mem, 2)

    class BMI(ctypes.Structure):
        _fields_ = [("biSize", ctypes.c_uint32), ("biWidth", ctypes.c_int32), ("biHeight", ctypes.c_int32),
                    ("biPlanes", ctypes.c_uint16), ("biBitCount", ctypes.c_uint16), ("biCompression", ctypes.c_uint32),
                    ("biSizeImage", ctypes.c_uint32), ("biXPelsPerMeter", ctypes.c_int32),
                    ("biYPelsPerMeter", ctypes.c_int32), ("biClrUsed", ctypes.c_uint32),
                    ("biClrImportant", ctypes.c_uint32)]

    bmi = BMI()
    bmi.biSize = ctypes.sizeof(BMI)
    bmi.biWidth = w
    bmi.biHeight = -h
    bmi.biPlanes = 1
    bmi.biBitCount = 32
    buf = ctypes.create_string_buffer(w * h * 4)
    g.GetDIBits(mem, bmp, 0, h, buf, ctypes.byref(bmi), 0)
    Image.frombuffer("RGBA", (w, h), buf.raw, "raw", "BGRA", 0, 1).convert("RGB").save(path)
    g.DeleteObject(bmp)
    g.DeleteDC(mem)
    user32.ReleaseDC(hw, hdc)


def wins(pid):
    out = []

    def cb(h, _):
        pp = wintypes.DWORD()
        user32.GetWindowThreadProcessId(h, ctypes.byref(pp))
        if pp.value == pid and user32.IsWindowVisible(h):
            n = user32.GetWindowTextLengthW(h)
            b = ctypes.create_unicode_buffer(n + 1)
            user32.GetWindowTextW(h, b, n + 1)
            out.append((h, b.value))
        return True

    user32.EnumWindows(PROC(cb), 0)
    return out


def wait_win(pid, title, timeout=12.0):
    end = time.time() + timeout
    while time.time() < end:
        for h, t in wins(pid):
            if t == title:
                return h
        time.sleep(0.2)
    return None


def find_all(ctrl, type_name, out, depth=0):
    if depth > 18:
        return
    try:
        kids = ctrl.GetChildren()
    except Exception:
        return
    for c in kids:
        try:
            if c.ControlTypeName == type_name:
                out.append(c)
        except Exception:
            pass
        find_all(c, type_name, out, depth + 1)


def text_names(ctrl):
    ts = []
    find_all(ctrl, "TextControl", ts)
    return [t.Name for t in ts]


def has_text(ctrl, keyword):
    ts = []
    find_all(ctrl, "TextControl", ts)
    for t in ts:
        try:
            if keyword in t.Name and not t.IsOffscreen:
                return True
        except Exception:
            pass
    return False


# 准备沙箱：自定义颜色 + 自定义背景图
shutil.rmtree(ROOT, ignore_errors=True)
os.makedirs(os.path.join(ROOT, "mods"))
shutil.rmtree(SHOTS, ignore_errors=True)
os.makedirs(SHOTS)

bg_path = os.path.join(ROOT, "bg.png")
img = Image.new("RGB", (960, 640))
px = img.load()
for y in range(640):
    for x in range(960):
        px[x, y] = (int(60 + 160 * x / 960), int(90 + 120 * y / 640), int(180 - 100 * x / 960))
img.save(bg_path)

cfg = {
    "WelcomeShown": True,
    "ThemeAccent": "custom",
    "CustomAccentR": 220,
    "CustomAccentG": 40,
    "CustomAccentB": 120,
    "CustomBackgroundPath": bg_path,
    "ActivePage": "settings",
    "ActiveSettingsTab": "personal",
}
with open(os.path.join(ROOT, "launcher_config.json"), "w", encoding="utf-8") as f:
    json.dump(cfg, f, ensure_ascii=False, indent=2)

env = os.environ.copy()
env["STS2_LAUNCHER_ROOT"] = ROOT
p = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))
main = wait_win(p.pid, "StS2 启动器", 12)
if not main:
    raise SystemExit("launcher window not found")
time.sleep(1.5)
win = auto.ControlFromHandle(main)

# --- 底部提示栏已删 ---
names = text_names(win)
print("bottom bar text gone:", not any("不改动游戏本体与存档" in n for n in names))
print("HintBar automation element exists:", win.TextControl(AutomationId="HintBar").Exists(1))

# --- 个性化页面：自定义颜色 + 自定义背景 ---
print("personal texts:", [n for n in names if "自定义" in n or "当前背景" in n][:8])
print("theme name text:", [n for n in names if n.startswith("自定义颜色")][:2])
sliders = []
find_all(win, "SliderControl", sliders)
print("slider count:", len(sliders), [getattr(s, "AutomationId", "") for s in sliders])
for s in sliders:
    try:
        print("  slider", s.AutomationId, "value:", s.GetRangeValuePattern().Value)
    except Exception as e:
        print("  slider", s.AutomationId, "value err", e)

grab(main, os.path.join(SHOTS, "personal_custom_bg.png"))

# 调整 R 滑动条为 30，检查配置与主题名实时更新
r_slider = win.SliderControl(AutomationId="CustomRSlider")
if r_slider.Exists(1):
    r_slider.GetRangeValuePattern().SetValue(30)
    time.sleep(0.5)
    cfg_now = json.load(open(os.path.join(ROOT, "launcher_config.json"), encoding="utf-8"))
    print("config after R=30:", cfg_now.get("CustomAccentR"), cfg_now.get("CustomAccentG"), cfg_now.get("CustomAccentB"))
    print("theme name after R=30:", [n for n in text_names(win) if n.startswith("自定义颜色")][:2])
    grab(main, os.path.join(SHOTS, "personal_rgb30.png"))

# --- Toast：点「清除背景」应弹出成功 Toast 并自动消失 ---
btn_clear = win.ButtonControl(AutomationId="BtnClearBackground")
print("BtnClearBackground enabled:", btn_clear.IsEnabled)
btn_clear.GetInvokePattern().Invoke()
time.sleep(0.35)
grab(main, os.path.join(SHOTS, "toast_success.png"))
print("toast success text visible:", has_text(win, "已清除自定义背景"))
cfg_now = json.load(open(os.path.join(ROOT, "launcher_config.json"), encoding="utf-8"))
print("config bg after clear:", repr(cfg_now.get("CustomBackgroundPath")))
time.sleep(3.4)
print("toast success auto dismissed:", not has_text(win, "已清除自定义背景"))

# 点「恢复默认配色」→ 成功 Toast
win.ButtonControl(Name="恢复默认配色").GetInvokePattern().Invoke()
time.sleep(0.35)
grab(main, os.path.join(SHOTS, "toast_success2.png"))
print("toast success2 text visible:", has_text(win, "已恢复默认配色"))
cfg_now = json.load(open(os.path.join(ROOT, "launcher_config.json"), encoding="utf-8"))
print("config theme after reset:", repr(cfg_now.get("ThemeAccent")))

try:
    win.GetWindowPattern().Close()
except Exception:
    pass
time.sleep(0.3)
p.terminate()
print("done")
