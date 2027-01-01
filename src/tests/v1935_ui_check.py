"""1.9.35 实机验证（UIA，不动鼠标）：
- 欢迎弹窗已删除（新配置启动直接进主窗口）
- 页面切换正常（开始/Mod/下载/游戏本体/设置）
- 自定义颜色「屏幕取色」：打开全屏取色覆盖层，Esc 或点击可结束
- 启动时检查更新：旧版本启动弹出「发现新版本」（含不再显示勾选框），勾选后稍后不再弹
"""
import ctypes
import json
import os
import shutil
import subprocess
import time
from ctypes import wintypes

import uiautomation as auto

auto.SetGlobalSearchTimeout(2)

NEW_EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.35\Sts2Launcher.exe"
OLD_EXE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox\old_launcher\Sts2Launcher.exe"
BASE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox"
ROOT_NEW = os.path.join(BASE, "v1935_new")
ROOT_OLD = os.path.join(BASE, "v1935_old")

user32 = ctypes.windll.user32
try:
    ctypes.windll.shcore.SetProcessDpiAwareness(2)
except Exception:
    user32.SetProcessDPIAware()
PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)


def wins(pid, visible=True):
    out = []

    def cb(h, _):
        pp = wintypes.DWORD()
        user32.GetWindowThreadProcessId(h, ctypes.byref(pp))
        if pp.value == pid and (not visible or user32.IsWindowVisible(h)):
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
        for h, t in wins(pid):
            if t == title:
                return h
        time.sleep(0.2)
    return None


def find_all(ctrl, type_name, out, depth=0):
    if depth > 18:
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


def post_key(hwnd, vk):
    user32.PostMessageW(hwnd, 0x0100, vk, 0x00010001)
    time.sleep(0.06)
    user32.PostMessageW(hwnd, 0x0101, vk, 0xC0010001)


def launch(exe, root, cfg=None):
    shutil.rmtree(root, ignore_errors=True)
    os.makedirs(os.path.join(root, "mods"))
    if cfg:
        json.dump(cfg, open(os.path.join(root, "launcher_config.json"), "w", encoding="utf-8"))
    env = os.environ.copy()
    env["STS2_LAUNCHER_ROOT"] = root
    return subprocess.Popen([exe], env=env, cwd=os.path.dirname(exe))


# ===== 1. 新版本：无欢迎弹窗 + 页面切换 + 屏幕取色 =====
cfg = {"WelcomeShown": False, "ThemeAccent": "custom", "CustomAccentR": 220,
       "CustomAccentG": 40, "CustomAccentB": 120, "ActivePage": "settings", "ActiveSettingsTab": "personal"}
p = launch(NEW_EXE, ROOT_NEW, cfg)
main = wait_win(p.pid, "StS2 启动器", 12)
time.sleep(1.2)
print("welcome dialog shown:", wait_win(p.pid, "欢迎使用 StS2 启动器", 0.5) is not None)
win = auto.ControlFromHandle(main)

# 页面切换：依次点顶栏
for tab in ("mods", "download", "game", "settings"):
    win.ButtonControl(AutomationId=tab).GetInvokePattern().Invoke()
    time.sleep(0.35)
print("page switch ok, personal texts:", [n for n in
      [t.Name for t in (lambda: (lambda out: (find_all(win, "TextControl", out), out)[1])([]))()] if "自定义" in n][:4])

# 屏幕取色：全屏覆盖层打开，Esc 取消
import threading

btn_pick = win.ButtonControl(AutomationId="BtnPickScreenColor")
print("BtnPickScreenColor exists:", btn_pick.Exists(1))
threading.Thread(target=lambda: btn_pick.GetInvokePattern().Invoke(), daemon=True).start()
picker = wait_win(p.pid, "屏幕取色", 4)
print("screen color picker opened:", picker is not None)
if picker:
    rc = wintypes.RECT()
    user32.GetWindowRect(picker, ctypes.byref(rc))
    print("picker size:", rc.right - rc.left, rc.bottom - rc.top)
    post_key(picker, 0x1B)
    time.sleep(0.7)
    print("picker closed by Esc:", wait_win(p.pid, "屏幕取色", 0.5) is None)

try:
    win.GetWindowPattern().Close()
except Exception:
    pass
time.sleep(0.3)
p.terminate()

# ===== 2. 旧版本启动：启动时检查更新弹窗 + 不再显示 =====
p = launch(OLD_EXE, ROOT_OLD, {"WelcomeShown": True})
main = wait_win(p.pid, "StS2 启动器", 12)
dlg = wait_win(p.pid, "发现新版本", 15)
print("startup update dialog:", dlg is not None)
if dlg:
    dw = auto.ControlFromHandle(dlg)
    texts = []
    find_all(dw, "TextControl", texts)
    print("dialog texts:", [t.Name for t in texts if t.Name.strip()][:4])
    cbs = []
    find_all(dw, "CheckBoxControl", cbs)
    print("dialog checkboxes:", [c.Name for c in cbs])
    if cbs:
        cbs[0].GetTogglePattern().Toggle()
        time.sleep(0.3)
        print("checkbox state after toggle:", cbs[0].GetTogglePattern().ToggleState)
    later = dw.ButtonControl(Name="稍后")
    print("has 稍后 button:", later.Exists(1))
    later.GetInvokePattern().Invoke()
    time.sleep(0.8)
    cfg_now = json.load(open(os.path.join(ROOT_OLD, "launcher_config.json"), encoding="utf-8"))
    print("SkipStartupUpdatePrompt saved:", cfg_now.get("SkipStartupUpdatePrompt"))
try:
    auto.ControlFromHandle(main).GetWindowPattern().Close()
except Exception:
    pass
time.sleep(0.3)
p.terminate()
time.sleep(0.5)

# 再次启动：勾了不再显示后不再弹更新窗
p = launch(OLD_EXE, ROOT_OLD, {"WelcomeShown": True, "SkipStartupUpdatePrompt": True})
main = wait_win(p.pid, "StS2 启动器", 12)
print("relaunch update dialog shown:", wait_win(p.pid, "发现新版本", 3.0) is not None)
p.terminate()
print("done")
