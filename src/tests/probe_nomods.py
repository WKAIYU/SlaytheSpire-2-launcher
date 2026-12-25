"""一次性验证：游戏是否识别裸 nomods 参数。
不做任何文件修改；启动游戏 -> 观察 godot.log -> 温和关闭。
"""
import ctypes
import hashlib
import json
import os
import subprocess
import sys
import time
from ctypes import wintypes

ROOT = r"D:\桌面\sljt2_108814\sljt2_108814"
EXE = os.path.join(ROOT, "SlayTheSpire2.exe")
LOG = r"C:\Users\wky\AppData\Roaming\SlayTheSpire2\logs\godot.log"
SAVE = r"C:\Users\wky\AppData\Roaming\SlayTheSpire2\steam\76561197960287930\settings.save"


def sha(path):
    try:
        return hashlib.sha256(open(path, "rb").read()).hexdigest()[:16]
    except Exception:
        return "n/a"


def gentle_close(pid):
    WM_CLOSE = 0x0010
    PROC = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def cb(hwnd, _):
        got = wintypes.DWORD()
        ctypes.windll.user32.GetWindowThreadProcessId(hwnd, ctypes.byref(got))
        if got.value == pid:
            ctypes.windll.user32.PostMessageW(hwnd, WM_CLOSE, 0, 0)
        return True

    ctypes.windll.user32.EnumWindows(PROC(cb), 0)


save_before = sha(SAVE)
log_before = ""
if os.path.exists(LOG):
    try:
        log_before = open(LOG, "r", encoding="utf-8", errors="replace").read()
    except Exception:
        pass

proc = subprocess.Popen([EXE, "nomods"], cwd=ROOT,
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
needles = ("skipping mod initialization", "passed as executable argument")
found = False
elapsed = 0
tail = ""
for i in range(1, 51):
    time.sleep(1)
    elapsed = i
    try:
        text = open(LOG, "r", encoding="utf-8", errors="replace").read()
    except Exception:
        text = ""
    if text != log_before:
        tail = text
    if any(n in text for n in needles):
        found = True
        break
    if proc.poll() is not None:
        tail = text
        break

modded_banner = "RUNNING MODDED!" in tail
cmdline_lines = [ln.strip() for ln in tail.splitlines()
                 if "Command Line Args:" in ln or "User Command Line Args:" in ln]
skip_lines = [ln.strip() for ln in tail.splitlines()
              if "nomods" in ln.lower() or "skipping mod initialization" in ln.lower()]

gentle_close(proc.pid)
for _ in range(6):
    if proc.poll() is not None:
        break
    time.sleep(1)
if proc.poll() is None:
    proc.terminate()
    try:
        proc.wait(timeout=8)
    except Exception:
        proc.kill()

save_after = sha(SAVE)
result = {
    "verified": found,
    "elapsed_seconds": elapsed,
    "modded_banner_absent": not modded_banner,
    "skip_lines": skip_lines[:6],
    "cmdline_lines": cmdline_lines[:4],
    "save_before": save_before,
    "save_after": save_after,
    "save_unchanged": save_before == save_after,
    "log_tail": tail[-900:],
}
print(json.dumps(result, ensure_ascii=False, indent=2))
sys.exit(0 if found else 2)
