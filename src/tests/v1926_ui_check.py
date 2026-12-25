"""1.9.26 实机验证（UIA，不动鼠标）：历史备份列表里勾选一个旧版本 → 「删除选中版本」→ 确认 → 备份目录被删，其它备份与当前本体保留。"""
import ctypes
import os
import shutil
import subprocess
import threading
import time
from ctypes import wintypes

import uiautomation as auto

auto.SetGlobalSearchTimeout(2)

EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.26\Sts2Launcher.exe"
BASE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox"
ROOT = os.path.join(BASE, "v1926_backup")
BROOT = os.path.join(BASE, "_开发资料", "sts2_launcher_backup")

user32 = ctypes.windll.user32
PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


def enum_pid(pid):
    out = []

    def cb(h, _):
        p = wintypes.DWORD()
        user32.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and user32.IsWindowVisible(h):
            n = user32.GetWindowTextLengthW(h)
            buf = ctypes.create_unicode_buffer(n + 1)
            user32.GetWindowTextW(h, buf, n + 1)
            cls = ctypes.create_unicode_buffer(128)
            user32.GetClassNameW(h, cls, 128)
            out.append((h, buf.value, cls.value))
        return True

    user32.EnumWindows(PROC(cb), 0)
    return out


def wait_win(pid, title, timeout=6.0, exclude=()):
    end = time.time() + timeout
    while time.time() < end:
        for h, t, c in enum_pid(pid):
            if t == title and h not in exclude:
                return h, t, c
        time.sleep(0.15)
    return None


def find_all(ctrl, type_name, out, depth=0):
    if depth > 14:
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


# 准备沙箱：当前本体 v0.1.0 + 两个历史备份 v0.0.9 / v0.0.8
shutil.rmtree(ROOT, ignore_errors=True)
os.makedirs(ROOT)
open(os.path.join(ROOT, "SlayTheSpire2.exe"), "wb").write(b"MZ" + b"\0" * 100)
open(os.path.join(ROOT, "SlayTheSpire2.pck"), "wb").write(b"PCK")
open(os.path.join(ROOT, "release_info.json"), "w", encoding="utf-8").write(
    '{"version":"v0.1.0","commit":"abc","date":"2026-12-01"}')
os.makedirs(os.path.join(ROOT, "data_sts2_windows_x86_64"))
open(os.path.join(ROOT, "data_sts2_windows_x86_64", "steam_api64.dll"), "wb").write(b"emu")

shutil.rmtree(BROOT, ignore_errors=True)
for ver in ("v0.0.9", "v0.0.8"):
    d = os.path.join(BROOT, ver)
    os.makedirs(d)
    open(os.path.join(d, "SlayTheSpire2.exe"), "wb").write(b"MZ")
    open(os.path.join(d, "release_info.json"), "w", encoding="utf-8").write('{"version":"%s"}' % ver)

env = os.environ.copy()
env["STS2_LAUNCHER_ROOT"] = ROOT
p = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))
m = wait_win(p.pid, "StS2 启动器", 12)
if not m:
    raise SystemExit("launcher window not found")
main = m[0]
w = wait_win(p.pid, "欢迎使用 StS2 启动器", 1.5)
if w:
    b = auto.ControlFromHandle(w[0]).ButtonControl(Name="知道了")
    if b.Exists(1):
        b.GetInvokePattern().Invoke()
        time.sleep(0.6)

win = auto.ControlFromHandle(main)
win.ButtonControl(AutomationId="game").GetInvokePattern().Invoke()
time.sleep(1.0)

# 备份列表里的单选按钮（当前版本那项的单选是 Collapsed，可见的是 v0.0.9 / v0.0.8）
radios = []
find_all(win, "RadioButtonControl", radios)
vis = [r for r in radios if not r.IsOffscreen]
print("visible radios:", len(vis))
for r in vis:
    print("  radio name:", repr(r.Name), "offscreen:", r.IsOffscreen)

btn_del = win.ButtonControl(AutomationId="BtnDeleteBackup")
btn_sw = win.ButtonControl(AutomationId="BtnSwitchVersion")
print("BtnDeleteBackup before select:", btn_del.Exists(1), "enabled:", btn_del.IsEnabled)

if vis:
    try:
        vis[0].GetSelectionItemPattern().Select()
    except Exception as e:
        print("select exc:", repr(e))
        vis[0].GetTogglePattern().Toggle()
    time.sleep(0.6)
print("BtnDeleteBackup after select enabled:", btn_del.IsEnabled)
print("BtnSwitchVersion after select enabled:", btn_sw.IsEnabled)

th = threading.Thread(target=lambda: btn_del.GetInvokePattern().Invoke(), daemon=True)
th.start()
dlg = wait_win(p.pid, "删除历史备份", 4)
print("confirm dialog:", dlg)
if dlg:
    dw = auto.ControlFromHandle(dlg[0])
    for c in dw.GetChildren():
        print("  child:", c.ControlTypeName, repr(c.Name))
    ok = dw.ButtonControl(Name="确定删除")
    if ok.Exists(1):
        ok.GetInvokePattern().Invoke()
        time.sleep(1.5)

print("backup dirs after:", sorted(os.listdir(BROOT)) if os.path.isdir(BROOT) else "GONE")
print("current game kept:", os.path.isfile(os.path.join(ROOT, "SlayTheSpire2.exe")))
print("GameHint:", repr(win.TextControl(AutomationId="GameHint").Name))

radios2 = []
find_all(win, "RadioButtonControl", radios2)
print("visible radios after:", len([r for r in radios2 if not r.IsOffscreen]))
print("BtnDeleteBackup enabled after:", btn_del.IsEnabled)

try:
    win.GetWindowPattern().Close()
except Exception:
    pass
time.sleep(0.4)
p.terminate()
print("done")
