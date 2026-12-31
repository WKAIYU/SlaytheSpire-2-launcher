"""1.9.27 复查：关于页已无「更新了什么」更新报告卡片（仅保留关于启动器 + 文档）。"""
import ctypes
import os
import shutil
import subprocess
import time
from ctypes import wintypes

import uiautomation as auto

auto.SetGlobalSearchTimeout(2)
EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.27\Sts2Launcher.exe"
ROOT = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox\v1927_about"

user32 = ctypes.windll.user32
PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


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


shutil.rmtree(ROOT, ignore_errors=True)
os.makedirs(ROOT)
open(os.path.join(ROOT, "release_info.json"), "w", encoding="utf-8").write('{"version":"v0.1.0"}')
env = os.environ.copy()
env["STS2_LAUNCHER_ROOT"] = ROOT
p = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))
main = wait_win(p.pid, "StS2 启动器")
w = wait_win(p.pid, "欢迎使用 StS2 启动器", 1.5)
if w:
    b = auto.ControlFromHandle(w).ButtonControl(Name="知道了")
    if b.Exists(1):
        b.GetInvokePattern().Invoke()
        time.sleep(0.6)
win = auto.ControlFromHandle(main)
win.ButtonControl(AutomationId="settings").GetInvokePattern().Invoke()
time.sleep(0.7)
win.ButtonControl(AutomationId="about").GetInvokePattern().Invoke()
time.sleep(0.8)
texts = []
find_all(win, "TextControl", texts)
names = [t.Name for t in texts]
print("has 更新了什么:", any("更新了什么" in n for n in names))
print("has 关于启动器:", any(n == "关于启动器" for n in names))
print("has 文档:", any(n == "文档" for n in names))
print("AboutLauncherVersion:", repr(win.TextControl(AutomationId="AboutLauncherVersion").Name))
try:
    win.GetWindowPattern().Close()
except Exception:
    pass
time.sleep(0.3)
p.terminate()
print("done")
