"""实机验证：空目录（无本体）打开启动器 → 设置 → 点「一键启用联机补丁」→ 应弹出「未检测到游戏本体」提示，且不写任何补丁文件。
不使用真实鼠标：全部通过 UIA InvokePattern 触发。"""
import os
import shutil
import subprocess
import threading
import time

import uiautomation as auto

auto.SetGlobalSearchTimeout(3)

EXE = r"D:\桌面\sts2与启动器\_发布\StS2启动器-1.9.24\Sts2Launcher.exe"
ROOT = r"D:\桌面\sts2与启动器\_开发资料\launcher_src\tests\real_sandbox\nogame_ui"

shutil.rmtree(ROOT, ignore_errors=True)
os.makedirs(ROOT)

env = os.environ.copy()
env["STS2_LAUNCHER_ROOT"] = ROOT
p = subprocess.Popen([EXE], env=env, cwd=os.path.dirname(EXE))
print("pid", p.pid)

def find_win(pid, name=None):
    root = auto.GetRootControl()
    for w in root.GetChildren():
        try:
            if w.ProcessId == pid and w.ControlTypeName == "WindowControl":
                if name is None or w.Name == name:
                    return w
        except Exception:
            pass
    return None

win = None
for _ in range(20):
    time.sleep(0.5)
    win = find_win(p.pid)
    if win is not None:
        break
if win is None:
    raise SystemExit("window not found")
print("window:", repr(win.Name))

# 首次启动会弹欢迎向导，先点「知道了」
time.sleep(1.0)
know = win.ButtonControl(Name="知道了")
if know.Exists(1):
    know.GetInvokePattern().Invoke()
    time.sleep(0.8)
    print("welcome dismissed")

# 切到设置页（NavTab 的 Uid 映射成 AutomationId=settings）
tab = win.ButtonControl(AutomationId="settings")
print("TabSettings exists:", tab.Exists(1))
tab.GetInvokePattern().Invoke()
time.sleep(0.8)

# 确保在「通用」页签
gen = win.ButtonControl(AutomationId="general")
if gen.Exists(1):
    gen.GetInvokePattern().Invoke()
    time.sleep(0.6)

st = win.TextControl(AutomationId="OnlinePatchStatus")
print("status text:", repr(st.Name))

btn = win.ButtonControl(AutomationId="BtnOnlinePatchEnable")
print("BtnOnlinePatchEnable exists:", btn.Exists(1), "enabled:", btn.IsEnabled)

# 点击按钮（放到线程里，因为弹模态 MessageBox 后 Invoke 可能阻塞）
th = threading.Thread(target=lambda: btn.GetInvokePattern().Invoke(), daemon=True)
th.start()
time.sleep(2.0)

dlg = find_win(p.pid, "联机补丁")
print("dialog exists:", dlg is not None)
if dlg is None:
    print("top windows now:")
    for w in auto.GetRootControl().GetChildren():
        try:
            if w.ProcessId == p.pid:
                print("   ", w.ControlTypeName, repr(w.Name))
        except Exception:
            pass
if dlg is not None:
    for c in dlg.GetChildren():
        print("  child:", c.ControlTypeName, repr(c.Name))
    ok = dlg.ButtonControl(Name="确定")
    if ok.Exists(1):
        ok.GetInvokePattern().Invoke()
    time.sleep(0.8)

time.sleep(0.8)
files = sorted(os.listdir(ROOT))
print("sandbox files:", files)
bad = [f for f in files if f in ("winmm.dll", "winmm.txt", "SteamFix64.dll", "SteamFix.ini", "Sts2NetFix.dll", "direct64.dll")]
print("patch files leaked:", bad)
print("data dir exists:", os.path.isdir(os.path.join(ROOT, "data_sts2_windows_x86_64")))

st2 = win.TextControl(AutomationId="OnlinePatchStatus")
print("status text after:", repr(st2.Name))

log = os.path.join(ROOT, "launcher.log")
if os.path.exists(log):
    print("--- log tail ---")
    print(open(log, encoding="utf-8", errors="replace").read()[-500:])

try:
    win.GetWindowPattern().Close()
except Exception as e:
    print("close err", e)
time.sleep(0.5)
try:
    p.terminate()
except Exception:
    pass
print("done")
