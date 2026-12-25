"""截取启动器窗口用于视觉验收（需要 Pillow）。"""
import ctypes
import sys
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
        length = ctypes.windll.user32.GetWindowTextLengthW(hwnd)
        if length > 0:
            buf = ctypes.create_unicode_buffer(length + 1)
            ctypes.windll.user32.GetWindowTextW(hwnd, buf, length + 1)
            if title in buf.value and ctypes.windll.user32.IsWindowVisible(hwnd):
                r = RECT()
                ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(r))
                area = (r.right - r.left) * (r.bottom - r.top)
                found.append((area, hwnd))  # 选面积最大的，避开同名小弹窗
        return True

    ctypes.windll.user32.EnumWindows(PROC(cb), 0)
    found.sort(reverse=True)
    return found[0][1] if found else None


hwnd = None
for _ in range(20):
    hwnd = find_window("StS2")
    if hwnd:
        break
    time.sleep(0.5)

if not hwnd:
    print("window not found")
    sys.exit(1)

time.sleep(1.2)
rect = RECT()
ctypes.windll.user32.GetWindowRect(hwnd, ctypes.byref(rect))
# 附加到前台线程后才能真正把后台启动的窗口抢到最前面
foreground = ctypes.windll.user32.GetForegroundWindow()
tid_foreground = ctypes.windll.user32.GetWindowThreadProcessId(foreground, None)
tid_self = ctypes.windll.kernel32.GetCurrentThreadId()
ctypes.windll.user32.AttachThreadInput(tid_self, tid_foreground, True)
ctypes.windll.user32.ShowWindow(hwnd, 9)  # SW_RESTORE
ctypes.windll.user32.BringWindowToTop(hwnd)
ctypes.windll.user32.SetForegroundWindow(hwnd)
ctypes.windll.user32.AttachThreadInput(tid_self, tid_foreground, False)
time.sleep(1.0)

img = ImageGrab.grab(bbox=(rect.left, rect.top, rect.right, rect.bottom), all_screens=True)
out = r"D:\桌面\sljt2_108814\launcher_src\launcher_preview.png"
img.save(out)
center = img.convert("RGB").getpixel((img.width // 2, img.height // 2))
print("saved:", out, "size:", img.size, "center pixel:", center)
