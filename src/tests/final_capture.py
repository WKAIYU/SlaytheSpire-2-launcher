"""依次用不同配置启动启动器，截取各页面干净预览图（默认蓝主题）。"""
import ctypes, time, json, os, subprocess
from ctypes import wintypes
from PIL import ImageGrab

ctypes.windll.user32.SetProcessDPIAware()
EXE = r"D:\桌面\sljt2_108814\sljt2_108814\Sts2Launcher.exe"
CFG = r"D:\桌面\sljt2_108814\sljt2_108814\launcher_config.json"
OUT = r"D:\桌面\sljt2_108814\launcher_src"

class R(ctypes.Structure):
    _fields_ = [("l", ctypes.c_long), ("t", ctypes.c_long), ("r", ctypes.c_long), ("b", ctypes.c_long)]

def find_win():
    out = []
    P = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    def cb(h, _):
        n = ctypes.windll.user32.GetWindowTextLengthW(h)
        if n:
            b = ctypes.create_unicode_buffer(n + 1)
            ctypes.windll.user32.GetWindowTextW(h, b, n + 1)
            if "StS2" in b.value and ctypes.windll.user32.IsWindowVisible(h):
                rc = R(); ctypes.windll.user32.GetWindowRect(h, ctypes.byref(rc))
                out.append(((rc.r - rc.l) * (rc.b - rc.t), h))
        return True
    ctypes.windll.user32.EnumWindows(P(cb), 0)
    out.sort(reverse=True)
    return out[0][1] if out else None

def set_cfg(**kw):
    d = json.load(open(CFG, encoding="utf-8"))
    d.update(kw)
    json.dump(d, open(CFG, "w", encoding="utf-8"), ensure_ascii=False, indent=2)

def capture(name):
    hw = None
    for _ in range(40):
        hw = find_win()
        if hw: break
        time.sleep(0.4)
    if not hw:
        raise SystemExit("window not found for " + name)
    fg = ctypes.windll.user32.GetForegroundWindow()
    t1 = ctypes.windll.user32.GetWindowThreadProcessId(fg, None)
    t2 = ctypes.windll.kernel32.GetCurrentThreadId()
    ctypes.windll.user32.AttachThreadInput(t2, t1, True)
    ctypes.windll.user32.ShowWindow(hw, 9)
    ctypes.windll.user32.BringWindowToTop(hw)
    ctypes.windll.user32.SetForegroundWindow(hw)
    ctypes.windll.user32.AttachThreadInput(t2, t1, False)
    time.sleep(1.2)
    rc = R(); ctypes.windll.user32.GetWindowRect(hw, ctypes.byref(rc))
    img = ImageGrab.grab(bbox=(rc.l, rc.t, rc.r, rc.b), all_screens=True)
    img.save(os.path.join(OUT, name))
    print("saved", name, img.size)
    # 结束本实例，便于下一轮启动
    pid = wintypes.DWORD()
    ctypes.windll.user32.GetWindowThreadProcessId(hw, ctypes.byref(pid))
    subprocess.run(["taskkill", "/PID", str(pid.value), "/F"], capture_output=True)

plan = [
    ("cap_start.png", dict(ActivePage="start", ActiveSettingsTab="general")),
    ("cap_mods.png", dict(ActivePage="mods", ActiveSettingsTab="general")),
    ("cap_settings_general.png", dict(ActivePage="settings", ActiveSettingsTab="general")),
    ("cap_settings_personal.png", dict(ActivePage="settings", ActiveSettingsTab="personal")),
    ("cap_settings_about.png", dict(ActivePage="settings", ActiveSettingsTab="about")),
]

for fname, cfg in plan:
    set_cfg(**cfg)
    p = subprocess.Popen([EXE], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    try:
        capture(fname)
    finally:
        if p.poll() is None:
            p.kill()
    time.sleep(0.8)

# 收尾：恢复默认
set_cfg(ActivePage="start", ActiveSettingsTab="personal")
print("done")
