"""1.9.27 实机验证（UIA + 模拟键盘，不移动鼠标）：
用改名为 SlayTheSpire2.exe 的 ping 进程模拟「游戏运行中」→ 启动器不锁 Mod 管理；
在 Mod 页取消勾选 ModA → 记入待生效队列（界面显示「待禁用 · 退出后生效」、磁盘未动）；
结束假游戏进程 → 启动器 2 秒内自动把 ModA 移到 mods_disabled，待生效提示消失、启动按钮恢复。"""
import ctypes
import json
import os
import shutil
import subprocess
import time
from ctypes import wintypes

import uiautomation as auto

auto.SetGlobalSearchTimeout(2)

EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.27\Sts2Launcher.exe"
BASE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox"
ROOT = os.path.join(BASE, "v1927_running")
FAKE_DIR = os.path.join(BASE, "v1927_fakegame")

user32 = ctypes.windll.user32
try:
    ctypes.windll.shcore.SetProcessDpiAwareness(2)
except Exception:
    try:
        user32.SetProcessDPIAware()
    except Exception:
        pass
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
            out.append((h, buf.value))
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


def press_space(hwnd, el):
    el.SetFocus()
    time.sleep(0.25)
    user32.PostMessageW(hwnd, 0x0100, 0x20, 1)
    time.sleep(0.08)
    user32.PostMessageW(hwnd, 0x0101, 0x20, 0xC0000001)
    time.sleep(0.6)


def wait_for(cond, timeout=8.0, step=0.2):
    end = time.time() + timeout
    while time.time() < end:
        if cond():
            return True
        time.sleep(step)
    return False


# ===== 准备沙箱：当前本体 + mods/ModA ModB + mods_disabled/ModC =====
shutil.rmtree(ROOT, ignore_errors=True)
os.makedirs(ROOT)
open(os.path.join(ROOT, "SlayTheSpire2.exe"), "wb").write(b"MZ" + b"\0" * 100)
open(os.path.join(ROOT, "SlayTheSpire2.pck"), "wb").write(b"PCK")
open(os.path.join(ROOT, "release_info.json"), "w", encoding="utf-8").write('{"version":"v0.1.0"}')
os.makedirs(os.path.join(ROOT, "data_sts2_windows_x86_64"))
open(os.path.join(ROOT, "data_sts2_windows_x86_64", "steam_api64.dll"), "wb").write(b"emu")
for d, mid, name in [("mods/ModA", "moda", "模组A"), ("mods/ModB", "modb", "模组B"), ("mods_disabled/ModC", "modc", "模组C")]:
    pth = os.path.join(ROOT, d)
    os.makedirs(pth)
    open(os.path.join(pth, mid + ".json"), "w", encoding="utf-8").write(
        json.dumps({"id": mid, "name": name, "version": "1.0"}, ensure_ascii=False))
    open(os.path.join(pth, mid + ".pck"), "wb").write(b"pck")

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
user32.ShowWindow(main, 9)
user32.SetForegroundWindow(main)

# ===== 启动假游戏进程（进程名 SlayTheSpire2，无窗口）=====
shutil.rmtree(FAKE_DIR, ignore_errors=True)
os.makedirs(FAKE_DIR)
fake_exe = os.path.join(FAKE_DIR, "SlayTheSpire2.exe")
shutil.copy2(r"C:\Windows\System32\PING.EXE", fake_exe)
fake = subprocess.Popen([fake_exe, "-n", "120", "127.0.0.1"],
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                        creationflags=subprocess.CREATE_NO_WINDOW)
print("fake game pid:", fake.pid)

time.sleep(2.8)  # 等 2 秒轮询发现游戏在运行

btn_modded = win.ButtonControl(AutomationId="BtnModded")
btn_import = win.ButtonControl(AutomationId="BtnImport")
print("running: BtnModded enabled =", btn_modded.IsEnabled, "| BtnImport enabled =", btn_import.IsEnabled)

# 切到 Mod 页
win.ButtonControl(AutomationId="mods").GetInvokePattern().Invoke()
time.sleep(0.8)

cbs = []
find_all(win, "CheckBoxControl", cbs)
print("checkboxes:", len(cbs), [c.GetTogglePattern().ToggleState for c in cbs])

# 取消勾选第一项（ModA：模组A）
press_space(main, cbs[0])

pending_file = os.path.join(ROOT, "launcher_pending_mods.json")
print("pending file exists:", os.path.exists(pending_file))
if os.path.exists(pending_file):
    print("pending content:", open(pending_file, encoding="utf-8").read().replace("\n", " "))
print("ModA still in mods (disk untouched):", os.path.isdir(os.path.join(ROOT, "mods", "ModA")))
texts = []
find_all(win, "TextControl", texts)
notes = [t.Name for t in texts if "待" in t.Name and "生效" in t.Name]
print("pending notes in UI:", notes)
banner = [t.Name for t in texts if "项 Mod 改动待生效" in t.Name]
print("banner:", banner)
print("HintBar while running:", repr(win.TextControl(AutomationId="HintBar").Name))

# ===== 结束假游戏 =====
fake.terminate()
try:
    fake.wait(timeout=5)
except Exception:
    pass
print("fake game ended")

ok = wait_for(lambda: not os.path.exists(pending_file) and os.path.isdir(os.path.join(ROOT, "mods_disabled", "ModA")), 8)
print("auto-applied after exit:", ok)
print("mods dir:", sorted(os.listdir(os.path.join(ROOT, "mods"))))
print("mods_disabled dir:", sorted(os.listdir(os.path.join(ROOT, "mods_disabled"))))
time.sleep(0.8)
print("BtnModded enabled after exit:", btn_modded.IsEnabled)
texts2 = []
find_all(win, "TextControl", texts2)
print("banner after:", [t.Name for t in texts2 if "项 Mod 改动待生效" in t.Name])
print("HintBar:", repr(win.TextControl(AutomationId="HintBar").Name))

try:
    win.GetWindowPattern().Close()
except Exception:
    pass
time.sleep(0.4)
p.terminate()
shutil.rmtree(FAKE_DIR, ignore_errors=True)
print("done")
