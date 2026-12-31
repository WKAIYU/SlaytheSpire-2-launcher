"""1.9.25 实机验证（UIA Invoke，不动鼠标）：
A. 空目录点「一键启用联机补丁」→ 应弹启动器同款自定义弹窗（不是系统 MessageBox）
B. 带假本体的目录 → 游戏本体页「删除本体」→ 自定义确认弹窗 → 确定 → 本体文件被删、Mod/配置/文档保留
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

EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.25\Sts2Launcher.exe"
BASE = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox"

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


def start(root):
    shutil.rmtree(root, ignore_errors=True)
    os.makedirs(root)
    env = os.environ.copy()
    env["STS2_LAUNCHER_ROOT"] = root
    p = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))
    main = wait_win(p.pid, "StS2 启动器", 12)
    if not main:
        raise SystemExit("launcher window not found")
    w = wait_win(p.pid, "欢迎使用 StS2 启动器", 1.5)
    if w:
        c = auto.ControlFromHandle(w[0])
        b = c.ButtonControl(Name="知道了")
        if b.Exists(1):
            b.GetInvokePattern().Invoke()
            time.sleep(0.6)
    return p, main[0]


def close(p, main_hwnd):
    try:
        auto.ControlFromHandle(main_hwnd).GetWindowPattern().Close()
    except Exception:
        pass
    time.sleep(0.4)
    try:
        p.terminate()
    except Exception:
        pass


def click_async(el):
    def run():
        try:
            el.GetInvokePattern().Invoke()
            print("  [invoke returned]")
        except Exception as e:
            print("  [invoke exc]", repr(e))
    th = threading.Thread(target=run, daemon=True)
    th.start()
    return th


# ===== 场景 A：空目录，联机补丁错误弹窗 =====
print("=== A: 空目录联机补丁错误弹窗 ===")
root_a = os.path.join(BASE, "v1925_nogame")
p, main = start(root_a)
win = auto.ControlFromHandle(main)
win.ButtonControl(AutomationId="settings").GetInvokePattern().Invoke()
time.sleep(0.7)
click_async(win.ButtonControl(AutomationId="BtnOnlinePatchEnable"))
dlg = wait_win(p.pid, "联机补丁", 4)
print("dialog:", dlg)
if dlg:
    print("  class:", dlg[2], "(WPF=HwndWrapper..., 系统 MessageBox=#32770)")
    dw = auto.ControlFromHandle(dlg[0])
    for c in dw.GetChildren():
        print("  child:", c.ControlTypeName, repr(c.Name))
    ok = dw.ButtonControl(Name="知道了")
    if ok.Exists(1):
        ok.GetInvokePattern().Invoke()
        time.sleep(0.5)
print("sandbox A:", sorted(os.listdir(root_a)))
close(p, main)

# ===== 场景 B：删除本体 =====
print("\n=== B: 游戏本体页删除本体 ===")
root_b = os.path.join(BASE, "v1925_delete")
shutil.rmtree(root_b, ignore_errors=True)
os.makedirs(root_b)
# 先放好假本体 + 联机补丁 + 保留资产，再启动
open(os.path.join(root_b, "SlayTheSpire2.exe"), "wb").write(b"MZ" + b"\0" * 100)
open(os.path.join(root_b, "SlayTheSpire2.pck"), "wb").write(b"PCK")
open(os.path.join(root_b, "release_info.json"), "w", encoding="utf-8").write('{"version":"v0.1.0","commit":"abc","date":"2026-12-01"}')
os.makedirs(os.path.join(root_b, "data_sts2_windows_x86_64"))
open(os.path.join(root_b, "data_sts2_windows_x86_64", "steam_api64.dll"), "wb").write(b"emu")
open(os.path.join(root_b, "data_sts2_windows_x86_64", "game.pck"), "wb").write(b"data")
open(os.path.join(root_b, "winmm.dll"), "wb").write(b"patch")
open(os.path.join(root_b, "Sts2NetFix.dll"), "wb").write(b"patch")
os.makedirs(os.path.join(root_b, "mods", "SomeMod"))
open(os.path.join(root_b, "mods", "SomeMod", "mod.json"), "w", encoding="utf-8").write('{"id":"somemod"}')
open(os.path.join(root_b, "启动器使用说明.txt"), "w", encoding="utf-8").write("doc")
open(os.path.join(root_b, "首次使用.txt"), "w", encoding="utf-8").write("doc")
open(os.path.join(root_b, "launcher_config.json"), "w", encoding="utf-8").write("{}")

env = os.environ.copy()
env["STS2_LAUNCHER_ROOT"] = root_b
p = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))
m = wait_win(p.pid, "StS2 启动器", 12)
main = m[0]
w = wait_win(p.pid, "欢迎使用 StS2 启动器", 1.5)
if w:
    b = auto.ControlFromHandle(w[0]).ButtonControl(Name="知道了")
    if b.Exists(1):
        b.GetInvokePattern().Invoke()
        time.sleep(0.6)
win = auto.ControlFromHandle(main)
win.ButtonControl(AutomationId="game").GetInvokePattern().Invoke()
time.sleep(0.9)
btn = win.ButtonControl(AutomationId="BtnDeleteGame")
print("BtnDeleteGame exists:", btn.Exists(1), "enabled:", btn.IsEnabled)
print("version text:", repr(win.TextControl(AutomationId="GameVersionText").Name))
click_async(btn)
dlg = wait_win(p.pid, "删除游戏本体", 4)
print("confirm dialog:", dlg)
if dlg:
    dw = auto.ControlFromHandle(dlg[0])
    ok = dw.ButtonControl(Name="确定删除")
    print("  confirm btn exists:", ok.Exists(1))
    if ok.Exists(1):
        ok.GetInvokePattern().Invoke()
        time.sleep(1.5)
    # 若还有结果弹窗（失败提示）就点掉
    res = wait_win(p.pid, "删除游戏本体", 1.0, exclude=(dlg[0],))
    if res:
        rw = auto.ControlFromHandle(res[0])
        b2 = rw.ButtonControl(Name="知道了")
        if b2.Exists(1):
            b2.GetInvokePattern().Invoke()
            time.sleep(0.5)
time.sleep(0.8)
print("sandbox B files:", sorted(os.listdir(root_b)))
print("data dir exists:", os.path.isdir(os.path.join(root_b, "data_sts2_windows_x86_64")))
print("mods/SomeMod kept:", os.path.isfile(os.path.join(root_b, "mods", "SomeMod", "mod.json")))
print("GameVersionText after:", repr(win.TextControl(AutomationId="GameVersionText").Name))
print("GameHint:", repr(win.TextControl(AutomationId="GameHint").Name))
print("InfoIntegrity:", repr(win.TextControl(AutomationId="InfoIntegrity").Name))
print("BtnDeleteGame enabled after:", btn.IsEnabled)
close(p, main)
print("done")
