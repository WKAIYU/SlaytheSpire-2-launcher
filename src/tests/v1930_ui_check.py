"""1.9.30 实机验证（UIA + PrintWindow，不动鼠标）：
- 设置→个性化：主题色/界面标题下小字已删
- 设置→通用：无粘贴 nxm 链接入口
- 设置→高级：内置日志旁有「复制」按钮，点击后剪贴板拿到日志内容
- 设置→关于：新四行布局（图标+名称+版本 / 作者 / 开源项目与鸣谢 / 检查更新）
- 游戏本体页：历史备份无圆形单选，点击整行选中并启用按钮
"""
import ctypes
import os
import shutil
import subprocess
import threading
import time
from ctypes import wintypes

import uiautomation as auto

auto.SetGlobalSearchTimeout(2)

EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.30\Sts2Launcher.exe"
BASE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox"
ROOT = os.path.join(BASE, "v1930_ui")
BROOT = os.path.join(BASE, "_开发资料", "sts2_launcher_backup")
SHOTS = os.path.join(BASE, "v1930_shots")

user32 = ctypes.windll.user32
try:
    ctypes.windll.shcore.SetProcessDpiAwareness(2)
except Exception:
    user32.SetProcessDPIAware()
PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


class RECT(ctypes.Structure):
    _fields_ = [("l", ctypes.c_long), ("t", ctypes.c_long), ("r", ctypes.c_long), ("b", ctypes.c_long)]


def grab(hw, path):
    from PIL import Image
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


def enum_pid(pid):
    out = []

    def cb(h, _):
        p = wintypes.DWORD()
        user32.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and user32.IsWindowVisible(h):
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
        for h, t in enum_pid(pid):
            if t == title:
                return h
        time.sleep(0.2)
    return None


def find_all(ctrl, type_name, out, depth=0):
    if depth > 16:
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


def get_clipboard_text():
    k32 = ctypes.windll.kernel32
    user32.OpenClipboard(None)
    try:
        h = user32.GetClipboardData(13)  # CF_UNICODETEXT
        if not h:
            return ""
        k32.GlobalLock.restype = ctypes.c_void_p
        ptr = k32.GlobalLock(ctypes.c_void_p(h))
        try:
            return ctypes.wstring_at(ptr)
        finally:
            k32.GlobalUnlock(ctypes.c_void_p(h))
    finally:
        user32.CloseClipboard()


# 沙箱：当前本体 + 两个历史备份 + 假 mods
shutil.rmtree(ROOT, ignore_errors=True)
os.makedirs(ROOT)
open(os.path.join(ROOT, "SlayTheSpire2.exe"), "wb").write(b"MZ" + b"\0" * 100)
open(os.path.join(ROOT, "SlayTheSpire2.pck"), "wb").write(b"PCK")
open(os.path.join(ROOT, "release_info.json"), "w", encoding="utf-8").write('{"version":"v0.1.0"}')
os.makedirs(os.path.join(ROOT, "data_sts2_windows_x86_64"))
open(os.path.join(ROOT, "data_sts2_windows_x86_64", "steam_api64.dll"), "wb").write(b"emu")
os.makedirs(os.path.join(ROOT, "mods", "DemoMod"))
open(os.path.join(ROOT, "mods", "DemoMod", "demomod.json"), "w", encoding="utf-8").write(
    '{"id":"DemoMod","name":"演示 Mod","version":"1.0.0"}')
shutil.rmtree(BROOT, ignore_errors=True)
for ver in ("v0.0.9", "v0.0.8"):
    d = os.path.join(BROOT, ver)
    os.makedirs(d)
    open(os.path.join(d, "SlayTheSpire2.exe"), "wb").write(b"MZ")
    open(os.path.join(d, "release_info.json"), "w", encoding="utf-8").write('{"version":"%s"}' % ver)
shutil.rmtree(SHOTS, ignore_errors=True)
os.makedirs(SHOTS)

env = os.environ.copy()
env["STS2_LAUNCHER_ROOT"] = ROOT
p = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))
main = wait_win(p.pid, "StS2 启动器")
if not main:
    raise SystemExit("launcher window not found")
w = wait_win(p.pid, "欢迎使用 StS2 启动器", 1.5)
if w:
    b = auto.ControlFromHandle(w).ButtonControl(Name="知道了")
    if b.Exists(1):
        b.GetInvokePattern().Invoke()
        time.sleep(0.6)

win = auto.ControlFromHandle(main)
win.ButtonControl(AutomationId="settings").GetInvokePattern().Invoke()
time.sleep(0.8)

# --- 个性化：主题色 / 界面 下的小字已删 ---
win.ButtonControl(AutomationId="personal").GetInvokePattern().Invoke()
time.sleep(0.8)
names = text_names(win)
print("personal has 借鉴 PCL2:", any("借鉴 PCL2" in n for n in names))
print("personal has 浅色卡片风格:", any("浅色卡片风格" in n for n in names))
print("personal has 主题色:", any(n == "主题色" for n in names))
print("personal has 界面:", any(n == "界面" for n in names))
print("personal has 恢复默认配色:", any(n == "恢复默认配色" for n in names))
grab(main, os.path.join(SHOTS, "personal.png"))

# --- 通用：没有粘贴 nxm 链接入口 ---
win.ButtonControl(AutomationId="general").GetInvokePattern().Invoke()
time.sleep(0.8)
names = text_names(win)
print("general has 粘贴 nxm:", any("nxm" in n.lower() for n in names))
print("general has 登录 Nexus:", any(n == "登录 Nexus" for n in names))
grab(main, os.path.join(SHOTS, "general.png"))

# --- 高级：内置日志旁有「复制」按钮 ---
win.ButtonControl(AutomationId="advanced").GetInvokePattern().Invoke()
time.sleep(0.9)
btn_copy = win.ButtonControl(Name="复制")
print("advanced has 复制 button:", btn_copy.Exists(1))
if btn_copy.Exists(1):
    btn_copy.GetInvokePattern().Invoke()
    time.sleep(0.5)
    print("HintBar after copy:", repr(win.TextControl(AutomationId="HintBar").Name))
    clip = get_clipboard_text()
    print("clipboard len:", len(clip), "first line:", repr(clip.splitlines()[0] if clip else ""))
grab(main, os.path.join(SHOTS, "advanced.png"))

# --- 关于：新四行布局 ---
win.ButtonControl(AutomationId="about").GetInvokePattern().Invoke()
time.sleep(0.9)
names = text_names(win)
for key in ("Slay the Spire 2 启动器", "作者", "WKAIYU", "引用开源项目与鸣谢", "检查更新", "关于启动器", "文档"):
    print(f"about has {key}:", any(n == key for n in names))
print("AboutLauncherVersion:", repr(win.TextControl(AutomationId="AboutLauncherVersion").Name))
print("about has 7-Zip button:", win.ButtonControl(Name="7-Zip（LGPL）").Exists(1))
print("about has 检查更新 button:", win.ButtonControl(AutomationId="BtnCheckLauncherUpdate").Exists(1))
grab(main, os.path.join(SHOTS, "about.png"))

# 点检查更新（异步，Invoke 可能阻塞到网络返回）
btn_chk = win.ButtonControl(AutomationId="BtnCheckLauncherUpdate")
th = threading.Thread(target=lambda: btn_chk.GetInvokePattern().Invoke(), daemon=True)
th.start()
time.sleep(6)
st = win.TextControl(AutomationId="AboutUpdateStatus")
print("AboutUpdateStatus:", repr(st.Name))
print("BtnOpenRelease visible:", win.ButtonControl(AutomationId="BtnOpenRelease").Exists(1)
      and not win.ButtonControl(AutomationId="BtnOpenRelease").IsOffscreen)
grab(main, os.path.join(SHOTS, "about_checked.png"))

# --- 游戏本体页：无单选圆框，点击整行选中 ---
win.ButtonControl(AutomationId="game").GetInvokePattern().Invoke()
time.sleep(1.0)
radios = []
find_all(win, "RadioButtonControl", radios)
vis = [r for r in radios if not r.IsOffscreen]
print("game page visible radios:", len(vis))
btn_del = win.ButtonControl(AutomationId="BtnDeleteBackup")
btn_sw = win.ButtonControl(AutomationId="BtnSwitchVersion")
print("before select: del enabled", btn_del.IsEnabled, "switch enabled", btn_sw.IsEnabled)
# 找备份行文本 v0.0.9，向窗口投递点击消息（不移动真实鼠标）
target = None
for t in []:
    pass
ts = []
find_all(win, "TextControl", ts)
for t in ts:
    if t.Name == "v0.0.9":
        target = t
        break
print("found backup row text:", target is not None)
if target is not None:
    r = target.BoundingRectangle
    cx, cy = (r.left + r.right) // 2, (r.top + r.bottom) // 2
    pt = wintypes.POINT(cx, cy)
    user32.ScreenToClient(main, ctypes.byref(pt))
    lp = ((pt.y & 0xFFFF) << 16) | (pt.x & 0xFFFF)
    user32.PostMessageW(main, 0x0200, 0, lp)
    time.sleep(0.1)
    user32.PostMessageW(main, 0x0201, 1, lp)
    time.sleep(0.08)
    user32.PostMessageW(main, 0x0202, 0, lp)
    time.sleep(0.8)
print("after row click: del enabled", btn_del.IsEnabled, "switch enabled", btn_sw.IsEnabled)
print("GameHint:", repr(win.TextControl(AutomationId="GameHint").Name))
grab(main, os.path.join(SHOTS, "game.png"))

try:
    win.GetWindowPattern().Close()
except Exception:
    pass
time.sleep(0.3)
p.terminate()
print("done")
