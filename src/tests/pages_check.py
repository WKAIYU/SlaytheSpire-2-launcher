"""逐页截图验收：顶栏三栏目、设置三侧栏、主题换色、窗口最大化。"""
import ctypes
import time
from ctypes import wintypes

from PIL import ImageGrab

ctypes.windll.user32.SetProcessDPIAware()


class RECT(ctypes.Structure):
    _fields_ = [("left", ctypes.c_long), ("top", ctypes.c_long),
                ("right", ctypes.c_long), ("bottom", ctypes.c_long)]


def find_window(title):
    found = []
    PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def cb(hwnd, _):
        n = ctypes.windll.user32.GetWindowTextLengthW(hwnd)
        if n > 0:
            buf = ctypes.create_unicode_buffer(n + 1)
            ctypes.windll.user32.GetWindowTextW(hwnd, buf, n + 1)
            if title in buf.value and ctypes.windll.user32.IsWindowVisible(hwnd):
                r = RECT()
                ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(r))
                found.append(((r.right - r.left) * (r.bottom - r.top), hwnd))
        return True

    ctypes.windll.user32.EnumWindows(PROC(cb), 0)
    found.sort(reverse=True)
    return found[0][1] if found else None


hwnd = None
for _ in range(24):
    hwnd = find_window("StS2")
    if hwnd:
        break
    time.sleep(0.5)
if not hwnd:
    raise SystemExit("launcher window not found")

fg = ctypes.windll.user32.GetForegroundWindow()
t1 = ctypes.windll.user32.GetWindowThreadProcessId(fg, None)
t2 = ctypes.windll.kernel32.GetCurrentThreadId()
ctypes.windll.user32.AttachThreadInput(t2, t1, True)
ctypes.windll.user32.ShowWindow(hwnd, 9)
ctypes.windll.user32.BringWindowToTop(hwnd)
ctypes.windll.user32.SetForegroundWindow(hwnd)
ctypes.windll.user32.AttachThreadInput(t2, t1, False)
time.sleep(1.0)

r = RECT()
ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(r))
w, h = r.right - r.left, r.bottom - r.top
sx, sy = w / 920, h / 660  # 逻辑坐标 -> 物理像素


def L(x, y):
    return r.left + x * sx, r.top + y * sy


def click(x, y):
    ctypes.windll.user32.SetCursorPos(int(x), int(y))
    time.sleep(0.12)
    ctypes.windll.user32.mouse_event(0x0002, 0, 0, 0, 0)
    ctypes.windll.user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.6)


def shot(name):
    img = ImageGrab.grab(bbox=(r.left, r.top, r.right, r.bottom), all_screens=True)
    path = rf"D:\桌面\sljt2_108814\launcher_src\{name}"
    img.save(path)
    print("saved", name, img.size)


shot("page_start.png")

click(*L(154, 71))   # 顶栏 Mod
shot("page_mods.png")

click(*L(250, 71))   # 顶栏 设置
shot("page_settings_general.png")

click(*L(112, 184))  # 侧栏 个性化
shot("page_settings_personal.png")

click(*L(112, 228))  # 侧栏 关于
shot("page_settings_about.png")

click(*L(112, 140))  # 回 通用
click(*L(372, 192))  # 试试点主题色点（若当前非个性化页则无效）
shot("after_click.png")

# 最大化 / 还原
click(*L(851, 24))
time.sleep(0.8)
r2 = RECT()
ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(r2))
maximized = bool(ctypes.windll.user32.IsZoomed(hwnd))
img = ImageGrab.grab(bbox=(r2.left, r2.top, r2.right, r2.bottom), all_screens=True)
img.save(r"D:\桌面\sljt2_108814\launcher_src\page_maximized.png")
print("maximized:", maximized, "maximized size:", img.size)

# 还原
ctypes.windll.user32.ShowWindow(hwnd, 9)
time.sleep(0.5)
print("done")
