"""点击顶栏各栏目并截图，验证新页面与依赖提示。"""
import ctypes
import time
from ctypes import wintypes

from PIL import ImageGrab

OUT = r"D:\桌面\sljt2_108814\launcher_src"
ctypes.windll.user32.SetProcessDPIAware()


class R(ctypes.Structure):
    _fields_ = [('l', ctypes.c_long), ('t', ctypes.c_long),
                ('r', ctypes.c_long), ('b', ctypes.c_long)]


def find():
    out = []
    P = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def cb(h, _):
        n = ctypes.windll.user32.GetWindowTextLengthW(h)
        if n:
            b = ctypes.create_unicode_buffer(n + 1)
            ctypes.windll.user32.GetWindowTextW(h, b, n + 1)
            if 'StS2' in b.value and ctypes.windll.user32.IsWindowVisible(h):
                rc = R()
                ctypes.windll.user32.GetWindowRect(h, ctypes.byref(rc))
                out.append(((rc.r - rc.l) * (rc.b - rc.t), h))
        return True

    ctypes.windll.user32.EnumWindows(P(cb), 0)
    out.sort(reverse=True)
    return out[0][1] if out else None


def focus(hw):
    fg = ctypes.windll.user32.GetForegroundWindow()
    t1 = ctypes.windll.user32.GetWindowThreadProcessId(fg, None)
    t2 = ctypes.windll.kernel32.GetCurrentThreadId()
    ctypes.windll.user32.AttachThreadInput(t2, t1, True)
    ctypes.windll.user32.ShowWindow(hw, 9)
    ctypes.windll.user32.BringWindowToTop(hw)
    ctypes.windll.user32.SetForegroundWindow(hw)
    ctypes.windll.user32.AttachThreadInput(t2, t1, False)
    time.sleep(0.6)


def rect(hw):
    rc = R()
    ctypes.windll.user32.GetWindowRect(hw, ctypes.byref(rc))
    return rc.l, rc.t, rc.r, rc.b


def shot(hw, name):
    l, t, r, b = rect(hw)
    ImageGrab.grab(bbox=(l, t, r, b), all_screens=True).save(f"{OUT}\\{name}")
    print("saved", name)


def click(x, y):
    ctypes.windll.user32.SetCursorPos(int(x), int(y))
    time.sleep(0.25)
    ctypes.windll.user32.mouse_event(0x0002, 0, 0, 0, 0)
    time.sleep(0.08)
    ctypes.windll.user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(1.0)


hw = None
for _ in range(40):
    hw = find()
    if hw:
        break
    time.sleep(0.4)
if not hw:
    raise SystemExit("no window")
focus(hw)

l, t, r, b = rect(hw)
print("window rect", l, t, r, b, "size", r - l, b - t)

# 顶栏栏位：标题栏高度约 48，顶栏那一行大约在 t+62
# 按钮从左往右：开始 / Mod / 游戏本体 / 设置，起点约 l+40
BAR_Y = t + 82
# 先逐个点击并靠截图确认，这里按上一版布局推算后用截图校验
tab_y = BAR_Y
shot(hw, "ui_1_start.png")

# 为了稳妥，用键盘 Tab 焦点 + Enter 太脆弱；改为按已知列位置尝试
# 开始 x≈l+60, Mod x≈l+110, 游戏本体 x≈l+175, 设置 x≈l+250
for name, dx in [("ui_2_mods", 175), ("ui_3_game", 285), ("ui_4_settings", 400)]:
    click(l + dx, tab_y)
    shot(hw, name + ".png")

print("done")
