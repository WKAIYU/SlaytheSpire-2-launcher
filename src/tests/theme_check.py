"""[旧版] 验证主题色：切到菠萝黄再切回默认蓝。

注意：此脚本按旧实现编写（当时换色会重建窗口，脚本里留有 3 秒等待）。
现在的换色是即时生效、不重启、不重建窗口，请用 theme_dynamic_check.py 验收。
本文件保留作历史截图工具，硬编码输出路径可能已失效。
"""
import ctypes
import time
from ctypes import wintypes

from PIL import ImageGrab

ctypes.windll.user32.SetProcessDPIAware()


class RECT(ctypes.Structure):
    _fields_ = [("left", ctypes.c_long), ("top", ctypes.c_long),
                ("right", ctypes.c_long), ("bottom", ctypes.c_long)]


def find_window():
    found = []
    PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def cb(hwnd, _):
        n = ctypes.windll.user32.GetWindowTextLengthW(hwnd)
        if n:
            buf = ctypes.create_unicode_buffer(n + 1)
            ctypes.windll.user32.GetWindowTextW(hwnd, buf, n + 1)
            if "StS2" in buf.value and ctypes.windll.user32.IsWindowVisible(hwnd):
                r = RECT()
                ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(r))
                found.append(((r.right - r.left) * (r.bottom - r.top), hwnd))
        return True

    ctypes.windll.user32.EnumWindows(PROC(cb), 0)
    found.sort(reverse=True)
    return found[0][1] if found else None


r, sx, sy = RECT(), 1, 1


def refocus():
    global r, sx, sy
    hwnd = None
    for _ in range(24):
        hwnd = find_window()
        if hwnd:
            break
        time.sleep(0.4)
    if not hwnd:
        raise SystemExit("window not found")

    fg = ctypes.windll.user32.GetForegroundWindow()
    t1 = ctypes.windll.user32.GetWindowThreadProcessId(fg, None)
    t2 = ctypes.windll.kernel32.GetCurrentThreadId()
    ctypes.windll.user32.AttachThreadInput(t2, t1, True)
    ctypes.windll.user32.ShowWindow(hwnd, 9)
    ctypes.windll.user32.BringWindowToTop(hwnd)
    ctypes.windll.user32.SetForegroundWindow(hwnd)
    ctypes.windll.user32.AttachThreadInput(t2, t1, False)
    time.sleep(0.9)

    ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(r))
    sx = (r.right - r.left) / 920
    sy = (r.bottom - r.top) / 660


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
    img.save(rf"D:\桌面\sljt2_108814\launcher_src\{name}")
    print("saved", name, img.size)


refocus()
click(*L(250, 71))   # 设置
click(*L(112, 184))  # 个性化
click(*L(370, 194))  # 菠萝黄 -> 自动重启
time.sleep(3.0)
refocus()
shot("theme_amber.png")
click(*L(58, 71))    # 开始页
shot("theme_amber_start.png")

click(*L(250, 71))
click(*L(112, 184))
click(*L(248, 194))  # 龙猫蓝 -> 自动重启
time.sleep(3.0)
refocus()
click(*L(58, 71))
shot("theme_restored.png")
print("done")
