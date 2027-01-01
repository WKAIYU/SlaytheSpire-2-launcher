"""1.9.32 实机验证（UIA，不动鼠标）：
- 设置侧栏小字已删
- 开始页 / Mod 列表右键菜单（用键盘菜单键打开，不移动鼠标）
- 尖塔补给站健康检查显示「运行正常」（读取 /health 页面）
- 下载页选 Nexus 且未填 API Key 时弹出填写引导窗口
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

EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.32\Sts2Launcher.exe"
BASE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox"
ROOT = os.path.join(BASE, "v1932_ui")
SHOTS = os.path.join(BASE, "v1932_shots")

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
            cls = ctypes.create_unicode_buffer(128)
            user32.GetClassNameW(h, cls, 128)
            out.append((h, b.value, cls.value))
        return True

    user32.EnumWindows(PROC(cb), 0)
    return out


def wait_win(pid, title, timeout=10.0):
    end = time.time() + timeout
    while time.time() < end:
        for h, t, c in wins(pid):
            if t == title:
                return h
        time.sleep(0.15)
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


def text_names(ctrl):
    ts = []
    find_all(ctrl, "TextControl", ts)
    return [t.Name for t in ts]


def post_key(hwnd, vk):
    user32.PostMessageW(hwnd, 0x0100, vk, 0x00010001)
    time.sleep(0.06)
    user32.PostMessageW(hwnd, 0x0101, vk, 0xC0010001)


def menu_items(pid):
    # 弹出菜单是独立的 HwndWrapper 窗口，通过 UIA 根节点找 MenuItem
    root = auto.GetRootControl()
    items = []

    def walk(c, d=0):
        if d > 6:
            return
        try:
            if c.ControlTypeName == "MenuItemControl":
                items.append(c)
        except Exception:
            pass
        try:
            for k in c.GetChildren():
                walk(k, d + 1)
        except Exception:
            pass

    walk(root)
    return [(i.Name, i) for i in items if i.Name in
            ("原版运行", "加 Mod 运行", "打开游戏目录", "打开 mods 目录", "打开启动器日志",
             "禁用", "启用", "检查更新", "重命名", "上移", "下移", "打开所在目录", "删除")]


def close_popup(pid, main):
    extra = [h for h, t, c in wins(pid) if t == ""]
    for h in extra:
        post_key(h, 0x1B)
    post_key(main, 0x1B)
    time.sleep(0.4)


def post_click(main, ctrl):
    r = ctrl.BoundingRectangle
    cx, cy = (r.left + r.right) // 2, (r.top + r.bottom) // 2
    pt = wintypes.POINT(cx, cy)
    user32.ScreenToClient(main, ctypes.byref(pt))
    lp = ((pt.y & 0xFFFF) << 16) | (pt.x & 0xFFFF)
    user32.PostMessageW(main, 0x0200, 0, lp)
    time.sleep(0.08)
    user32.PostMessageW(main, 0x0201, 1, lp)
    time.sleep(0.06)
    user32.PostMessageW(main, 0x0202, 0, lp)


shutil.rmtree(ROOT, ignore_errors=True)
os.makedirs(os.path.join(ROOT, "mods", "DemoMod"))
os.makedirs(os.path.join(ROOT, "mods_disabled", "OffMod"))
open(os.path.join(ROOT, "mods", "DemoMod", "demomod.json"), "w", encoding="utf-8").write(
    '{"id":"DemoMod","name":"演示 Mod","version":"1.0.0"}')
open(os.path.join(ROOT, "mods_disabled", "OffMod", "offmod.json"), "w", encoding="utf-8").write(
    '{"id":"OffMod","name":"关闭的 Mod","version":"1.0.0"}')
shutil.rmtree(SHOTS, ignore_errors=True)
os.makedirs(SHOTS)

env = os.environ.copy()
env["STS2_LAUNCHER_ROOT"] = ROOT
p = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))
main = wait_win(p.pid, "StS2 启动器", 12)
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
time.sleep(0.3)

# --- 设置侧栏小字 ---
win.ButtonControl(AutomationId="settings").GetInvokePattern().Invoke()
time.sleep(0.7)
names = text_names(win)
print("settings has 小字:", any("设置保存在启动器同目录" in n for n in names))
win.ButtonControl(AutomationId="start").GetInvokePattern().Invoke()
time.sleep(0.6)

# --- 开始页右键菜单（键盘菜单键）---
btn = win.ButtonControl(AutomationId="BtnModded")
btn.SetFocus()
time.sleep(0.2)
post_key(main, 0x5D)
time.sleep(0.7)
items = menu_items(p.pid)
print("start menu items:", [n for n, _ in items])
close_popup(p.pid, main)

# --- Mod 列表右键菜单 ---
win.ButtonControl(AutomationId="mods").GetInvokePattern().Invoke()
time.sleep(0.9)
cbs = []
find_all(win, "CheckBoxControl", cbs)
vis = [c for c in cbs if not c.IsOffscreen]
print("mod checkboxes:", len(vis))
if vis:
    vis[0].SetFocus()
    time.sleep(0.2)
    post_key(main, 0x5D)
    time.sleep(0.7)
    items = menu_items(p.pid)
    print("mod menu items:", [n for n, _ in items])
    dis = [c for n, c in items if n == "禁用"]
    if dis:
        dis[0].GetInvokePattern().Invoke()
        time.sleep(1.0)
    print("mods dir:", os.listdir(os.path.join(ROOT, "mods")))
    print("disabled dir:", os.listdir(os.path.join(ROOT, "mods_disabled")))
    print("HintBar:", repr(win.TextControl(AutomationId="HintBar").Name))

# --- 下载页：健康状态 + Nexus 引导 ---
win.ButtonControl(AutomationId="download").GetInvokePattern().Invoke()
time.sleep(1.0)
ok_health = False
for _ in range(30):
    time.sleep(0.5)
    ns = text_names(win)
    if any(n == "正常" for n in ns):
        ok_health = True
        break
print("apricity health shows 正常:", ok_health)
print("download texts sample:", [n for n in text_names(win) if "补给站" in n or "运行" in n or "可浏览" in n][:10])

# 聚焦线路下拉框，按方向上键从「尖塔补给站」切到「Nexus Mods」（不填 Key 应弹出引导）
combo = win.ComboBoxControl(AutomationId="SourceCombo")
combo.SetFocus()
time.sleep(0.3)
post_key(main, 0x26)
dlg_h = wait_win(p.pid, "填写 Nexus API Key", 5)
print("nexus guide dialog:", dlg_h is not None)
if dlg_h:
    dlg = auto.ControlFromHandle(dlg_h)
    dtexts = text_names(dlg)
    print("dialog texts:", dtexts[:6])
    okbtn = dlg.ButtonControl(Name="保存并加载")
    okbtn.GetInvokePattern().Invoke()
    time.sleep(0.4)
    print("dialog still open after empty save:", wait_win(p.pid, "填写 Nexus API Key", 0.5) is not None)
    print("dialog hint:", [n for n in text_names(dlg) if "请先" in n][:2])
    cancel = dlg.ButtonControl(Name="取消")
    cancel.GetInvokePattern().Invoke()
    time.sleep(0.6)
    print("DownloadHint after cancel:", repr(win.TextControl(AutomationId="DownloadHint").Name))

print("done")
try:
    win.GetWindowPattern().Close()
except Exception:
    pass
time.sleep(0.3)
p.terminate()
