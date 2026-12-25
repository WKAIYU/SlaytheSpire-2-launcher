"""点开下拉框与导入菜单并截图，用于验证菜单控件风格适配。"""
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
                found.append(hwnd)
        return True

    ctypes.windll.user32.EnumWindows(PROC(cb), 0)
    return found[0] if found else None


def click(x, y):
    ctypes.windll.user32.SetCursorPos(int(x), int(y))
    time.sleep(0.15)
    ctypes.windll.user32.mouse_event(0x0002, 0, 0, 0, 0)
    ctypes.windll.user32.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.55)


def escape():
    ctypes.windll.user32.keybd_event(0x1B, 0, 0, 0)
    ctypes.windll.user32.keybd_event(0x1B, 0, 2, 0)
    time.sleep(0.35)


hwnd = find_window("StS2")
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
time.sleep(0.8)

r = RECT()
ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(r))
w, h = r.right - r.left, r.bottom - r.top

# 位置按 800x760 物理像素的窗口比例换算，兼容不同 DPI
def px(x, y):
    return r.left + x * w / 800, r.top + y * h / 760

def shot(name):
    img = ImageGrab.grab(bbox=(r.left, r.top, r.right, r.bottom), all_screens=True)
    path = rf"D:\桌面\sljt2_108814\launcher_src\{name}"
    img.save(path)
    print("saved", path, img.size)

# 下拉框
click(*px(631, 268))
shot("combo_open.png")
escape()

# 导入菜单
click(*px(700, 365))
shot("import_menu.png")
escape()

# 最小化按钮
click(*px(713, 28))
iconic = bool(ctypes.windll.user32.IsIconic(hwnd))
print("minimize button works:", iconic)
ctypes.windll.user32.ShowWindow(hwnd, 9)  # SW_RESTORE
time.sleep(0.4)

print("done")
