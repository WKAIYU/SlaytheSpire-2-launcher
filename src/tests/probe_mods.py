"""启动游戏并读取 godot.log，确认 mod 实际加载情况与依赖报错。
不做任何写入；结束后温和关闭游戏进程。
"""
import ctypes
import json
import os
import re
import subprocess
import sys
import time
from ctypes import wintypes

ROOT = r"D:\桌面\sljt2_108814\sljt2_108814"
EXE = os.path.join(ROOT, "SlayTheSpire2.exe")
LOG = r"C:\Users\wky\AppData\Roaming\SlayTheSpire2\logs\godot.log"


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


before = ""
if os.path.exists(LOG):
    try:
        before = open(LOG, "r", encoding="utf-8", errors="replace").read()
    except Exception:
        pass

proc = subprocess.Popen([EXE], cwd=ROOT,
                        stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)

text = ""
deadline = time.time() + 75
stable = 0
while time.time() < deadline:
    time.sleep(1.5)
    try:
        text = open(LOG, "r", encoding="utf-8", errors="replace").read()
    except Exception:
        text = ""
    if text and text != before:
        # 日志里出现 RUNNING MODDED! 或明确错误后再多等一会
        if "RUNNING MODDED" in text or re.search(r"(?i)error|exception|failed", text):
            time.sleep(3)
            try:
                text = open(LOG, "r", encoding="utf-8", errors="replace").read()
            except Exception:
                pass
            break
        stable += 1
        if stable > 12:
            break

gentle_close(proc.pid)
for _ in range(8):
    if proc.poll() is not None:
        break
    time.sleep(1)
if proc.poll() is None:
    proc.terminate()
    try:
        proc.wait(timeout=8)
    except Exception:
        proc.kill()

lines = [ln.rstrip() for ln in text.splitlines()]

keys = ("mod", "manifest", "depend", "pck", "dll", "harmony", "patch",
        "loaded", "loading", "skipping", "disable", "version", "error",
        "exception", "fail", "warn", "MIGRATION", "semantic")
hits = [ln for ln in lines if any(k in ln.lower() for k in keys)]

print("=" * 100)
print("=== 日志中与 mod 相关的行 ===")
for ln in hits:
    print(" ", ln[:400])
print("=" * 100)
print(f"日志总行数: {len(lines)}")
print(json.dumps({"log_tail": lines[-40:]}, ensure_ascii=False, indent=2))
