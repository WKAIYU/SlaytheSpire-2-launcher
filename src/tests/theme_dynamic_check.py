"""动态换色验收：启动 exe -> 记录窗口句柄/位置 -> 点主题色 -> 校验无重建 + 即时变色。

判定项：
  * 窗口句柄不变、rect 不变、进程不重启（说明没有重建窗口 / 重启进程）
  * launcher_config.json 的 ThemeAccent 更新
  * 截图中主题色像素数量发生切换（说明已创建窗口确实即时变色）
  * launcher.log 无「主题换色失败 / 被冻结 / XamlParseException」
用法: python theme_dynamic_check.py [--keep]   (--keep 结束后不关闭启动器)
"""
import ctypes
import json
import os
import subprocess
import sys
import time
from ctypes import wintypes

from PIL import ImageGrab

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
GAME = None
for cand in (os.path.join(ROOT, "..", "..", "游戏与启动器"),
             os.path.join(ROOT, "..", "..", "游戏与启动器")):
    p = os.path.abspath(cand)
    if os.path.exists(os.path.join(p, "SlayTheSpire2.exe")):
        GAME = p
        break
if GAME is None:
    GAME = os.environ.get("STS2_GAME_DIR", "")
EXE = os.path.join(GAME, "Sts2Launcher.exe")
CFG = os.path.join(GAME, "launcher_config.json")
LOG = os.path.join(GAME, "launcher.log")

u = ctypes.windll.user32
u.SetProcessDPIAware()


class R(ctypes.Structure):
    _fields_ = [("l", ctypes.c_long), ("t", ctypes.c_long),
                ("r", ctypes.c_long), ("b", ctypes.c_long)]


def find():
    out = []
    P = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)

    def cb(h, _):
        n = u.GetWindowTextLengthW(h)
        if n:
            b = ctypes.create_unicode_buffer(n + 1)
            u.GetWindowTextW(h, b, n + 1)
            if "StS2" in b.value and u.IsWindowVisible(h):
                rc = R()
                u.GetWindowRect(h, ctypes.byref(rc))
                out.append(((rc.r - rc.l) * (rc.b - rc.t), h))
        return True

    u.EnumWindows(P(cb), 0)
    out.sort(reverse=True)
    return out[0][1] if out else None


def rect(h):
    rc = R()
    u.GetWindowRect(h, ctypes.byref(rc))
    return (rc.l, rc.t, rc.r, rc.b)


def focus(h):
    # Windows 限制跨进程抢焦点，需 AttachThreadInput；再临时置顶，保证屏幕截图拍到的是启动器
    fg = u.GetForegroundWindow()
    t1 = u.GetWindowThreadProcessId(fg, None)
    t2 = ctypes.windll.kernel32.GetCurrentThreadId()
    u.AttachThreadInput(t2, t1, True)
    u.ShowWindow(h, 9)
    u.BringWindowToTop(h)
    u.SetForegroundWindow(h)
    u.AttachThreadInput(t2, t1, False)
    u.SetWindowPos(h, -1, 0, 0, 0, 0, 0x0001 | 0x0002)  # HWND_TOPMOST
    time.sleep(0.9)


def click(x, y):
    u.SetCursorPos(int(x), int(y))
    time.sleep(0.18)
    u.mouse_event(0x0002, 0, 0, 0, 0)
    time.sleep(0.06)
    u.mouse_event(0x0004, 0, 0, 0, 0)
    time.sleep(0.8)


def shot(name, h, bounds):
    l, t, r, b = bounds
    img = ImageGrab.grab(bbox=(l, t, r, b), all_screens=True).convert("RGB")
    img.save(os.path.join(ROOT, name))
    return img


def near(img, rgb, tol=26):
    px = img.load()
    w, h = img.size
    c = 0
    for y in range(0, h, 2):
        for x in range(0, w, 2):
            rr, gg, bb = px[x, y]
            if abs(rr - rgb[0]) <= tol and abs(gg - rgb[1]) <= tol and abs(bb - rgb[2]) <= tol:
                c += 1
    return c


BLUE = (0x1B, 0x7A, 0xD6)
AMBER = (0xB8, 0x79, 0x1B)
TEAL = (0x0E, 0x9A, 0x9A)


def centroid(img, rgb, tol=30):
    """在截图（物理像素）里找某个纯色圆点的中心，用中位数抵抗零散噪点。"""
    px = img.load()
    w, h = img.size
    xs, ys = [], []
    for y in range(h):
        for x in range(w):
            rr, gg, bb = px[x, y][:3]
            if abs(rr - rgb[0]) <= tol and abs(gg - rgb[1]) <= tol and abs(bb - rgb[2]) <= tol:
                xs.append(x)
                ys.append(y)
    if not xs:
        return None
    xs.sort()
    ys.sort()
    return (xs[len(xs) // 2], ys[len(ys) // 2])


def cfg():
    with open(CFG, encoding="utf-8") as f:
        return json.load(f)


def logall():
    try:
        with open(LOG, encoding="utf-8", errors="replace") as f:
            return f.read()
    except OSError:
        return ""


def restore_cfg(original):
    with open(CFG, "w", encoding="utf-8") as f:
        json.dump(original, f, ensure_ascii=False, indent=2)


def stop_process(p, hwnd=None):
    if hwnd:
        u.SetWindowPos(hwnd, -2, 0, 0, 0, 0, 0x0001 | 0x0002)  # HWND_NOTOPMOST
        u.PostMessageW(hwnd, 0x0010, 0, 0)
    time.sleep(0.8)
    if p.poll() is None:
        p.terminate()
        try:
            p.wait(timeout=5)
        except subprocess.TimeoutExpired:
            p.kill()


def main():
    base_log = logall()
    original_cfg = cfg()
    # 固定落到「设置 → 个性化」，避免上一次会话留在别的页面；结束后还原
    forced = dict(original_cfg)
    forced["ActivePage"] = "settings"
    forced["ActiveSettingsTab"] = "personal"
    with open(CFG, "w", encoding="utf-8") as f:
        json.dump(forced, f, ensure_ascii=False, indent=2)
    print("EXE:", EXE)
    p = subprocess.Popen([EXE], cwd=GAME)
    h = None
    for _ in range(40):
        h = find()
        if h:
            break
        time.sleep(0.4)
    if not h:
        stop_process(p)
        restore_cfg(original_cfg)
        raise SystemExit("FAIL: window not found")
    focus(h)
    time.sleep(0.5)
    h = find()
    rc0 = rect(h)
    print("hwnd=%s rect=%s pid=%s theme=%s" % (h, rc0, p.pid, cfg().get("ThemeAccent")))
    if (rc0[2] - rc0[0]) < 700:
        print("FAIL: 主窗口未正常显示（疑似错误弹窗）")
        print("--- new log ---")
        print(logall()[len(base_log):][-2500:])
        stop_process(p, h)
        restore_cfg(original_cfg)
        return 2

    img0 = shot("dyn_before.png", h, rc0)
    c0b, c0a = near(img0, BLUE), near(img0, AMBER)
    print("before  blue=%d amber=%d" % (c0b, c0a))

    l, t, _, _ = rc0
    # 直接按颜色定位色点，不依赖布局坐标 / DPI 缩放
    amber_c = centroid(img0, AMBER)
    teal_c = centroid(img0, TEAL)
    if not amber_c or not teal_c:
        print("FAIL: 截图中未找到主题色圆点（当前不在个性化页？）")
        print("amber=%s teal=%s" % (amber_c, teal_c))
        stop_process(p, h)
        restore_cfg(original_cfg)
        return 2
    spacing = (amber_c[0] - teal_c[0]) / 2.0  # teal 是第 2 个，amber 是第 4 个
    blue_c = (teal_c[0] - spacing, teal_c[1])
    print("swatches: blue=%s amber=%s spacing=%.1f" % (blue_c, amber_c, spacing))

    def screen(c):
        return l + c[0], t + c[1]

    click(*screen(amber_c))   # 菠萝黄
    time.sleep(1.0)

    h2 = find()
    rc1 = rect(h2) if h2 else None
    img1 = shot("dyn_amber.png", h2, rc1) if h2 else None
    c1b, c1a = (near(img1, BLUE), near(img1, AMBER)) if img1 else (-1, -1)
    print("after   hwnd=%s rect=%s alive=%s theme=%s" %
          (h2, rc1, p.poll() is None, cfg().get("ThemeAccent")))
    print("after   blue=%d amber=%d" % (c1b, c1a))

    newlog = logall()[len(base_log):]
    print("--- new log ---")
    print(newlog[-1500:])

    ok_hwnd = h2 == h
    ok_rect = rc1 == rc0
    ok_proc = p.poll() is None
    ok_cfg = cfg().get("ThemeAccent") == "amber"
    ok_color = c1a > c0a and c1a > c1b
    ok_log = not any(k in newlog for k in ("主题换色失败", "被冻结", "XamlParseException", "初始化失败"))
    print("--- verdict ---")
    print("SAME_HWND=%s SAME_RECT=%s NO_RESTART=%s THEME_SAVED=%s INSTANT_RECOLOR=%s CLEAN_LOG=%s" %
          (ok_hwnd, ok_rect, ok_proc, ok_cfg, ok_color, ok_log))

    if h2:
        focus(h2)
        click(*screen(blue_c))   # 恢复龙猫蓝
        time.sleep(0.7)
        h3 = find()
        if h3:
            shot("dyn_restored.png", h3, rect(h3))
        print("restored theme=%s SAME_HWND=%s" % (cfg().get("ThemeAccent"), h3 == h))

    if "--keep" not in sys.argv:
        stop_process(p, find())
        restore_cfg(original_cfg)
    print("done")
    return 0 if all((ok_hwnd, ok_rect, ok_proc, ok_cfg, ok_color, ok_log)) else 1


if __name__ == "__main__":
    sys.exit(main())
