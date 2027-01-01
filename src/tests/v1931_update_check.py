"""1.9.31 实机验证（UIA，不动鼠标）：旧版本启动器检查更新 → 弹窗询问 → 点「立即更新」→
从 GitHub 下载最新安装包 → 启动安装向导 → 当前启动器退出。"""
import ctypes
import os
import shutil
import subprocess
import threading
import time
from ctypes import wintypes

import uiautomation as auto

auto.SetGlobalSearchTimeout(2)

EXE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox\old_launcher\Sts2Launcher.exe"
BASE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox"
ROOT = os.path.join(BASE, "v1931_update")
TEMP_DIR = os.path.join(os.environ.get("TEMP", ""), "StS2Launcher-update")

user32 = ctypes.windll.user32
PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


def enum_all():
    out = []

    def cb(h, _):
        p = wintypes.DWORD()
        user32.GetWindowThreadProcessId(h, ctypes.byref(p))
        if user32.IsWindowVisible(h):
            n = user32.GetWindowTextLengthW(h)
            b = ctypes.create_unicode_buffer(n + 1)
            user32.GetWindowTextW(h, b, n + 1)
            out.append((p.value, h, b.value))
        return True

    user32.EnumWindows(PROC(cb), 0)
    return out


def wait_win(pid, title, timeout=12.0):
    end = time.time() + timeout
    while time.time() < end:
        for p, h, t in enum_all():
            if p == pid and t == title:
                return h
        time.sleep(0.2)
    return None


def wait_any_title(title, timeout=30.0):
    end = time.time() + timeout
    while time.time() < end:
        for p, h, t in enum_all():
            if t == title:
                return p, h
        time.sleep(0.2)
    return None, None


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
os.makedirs(os.path.join(ROOT, "mods"))
if os.path.isdir(TEMP_DIR):
    shutil.rmtree(TEMP_DIR, ignore_errors=True)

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
time.sleep(0.6)
win.ButtonControl(AutomationId="about").GetInvokePattern().Invoke()
time.sleep(0.8)
print("about version:", repr(win.TextControl(AutomationId="AboutLauncherVersion").Name))

btn_chk = win.ButtonControl(AutomationId="BtnCheckLauncherUpdate")
threading.Thread(target=lambda: btn_chk.GetInvokePattern().Invoke(), daemon=True).start()

# 等待「发现新版本」确认窗
dlg_h = wait_win(p.pid, "发现新版本", 15)
print("update dialog:", dlg_h is not None)
if not dlg_h:
    print("status:", repr(win.TextControl(AutomationId="AboutUpdateStatus").Name))
    p.terminate()
    raise SystemExit(1)

dlg = auto.ControlFromHandle(dlg_h)
texts = []
find_all(dlg, "TextControl", texts)
print("dialog texts:", [t.Name for t in texts if t.Name.strip()])
go = dlg.ButtonControl(Name="立即更新")
print("has 立即更新 button:", go.Exists(1))
go.GetInvokePattern().Invoke()
print("clicked 立即更新")

# 等待下载并启动安装向导（独立进程，标题「安装 StS2 启动器」）
inst_pid, inst_h = wait_any_title("安装 StS2 启动器", 420)
print("installer window:", inst_h is not None, "pid:", inst_pid)
print("launcher exited:", p.poll() is not None, "code:", p.poll())

files = []
if os.path.isdir(TEMP_DIR):
    for f in os.listdir(TEMP_DIR):
        files.append((f, os.path.getsize(os.path.join(TEMP_DIR, f))))
print("downloaded files:", files)

if inst_h:
    inst = auto.ControlFromHandle(inst_h)
    edits = []
    find_all(inst, "EditControl", edits)
    for e in edits:
        try:
            print("installer path box:", repr(e.GetValuePattern().Value))
        except Exception:
            pass
    try:
        inst.GetWindowPattern().Close()
    except Exception:
        pass
    time.sleep(0.4)

if p.poll() is None:
    p.terminate()
print("done")
