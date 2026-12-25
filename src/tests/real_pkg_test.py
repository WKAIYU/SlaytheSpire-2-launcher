"""真实本体包的导入/回滚往返测试（用真实 zip，但装进沙箱目录）。

验证：
  - 真实 zip（多层目录、200+ 文件）能被正确识别与解压
  - 版本从包内 release_info.json 读出
  - 覆盖后游戏文件是新版本，用户资产保留
  - 回滚后完全恢复
"""
import os
import shutil
import subprocess
import sys

ROOT = r"D:\桌面\sljt2_108814\launcher_src\tests"
SB = os.path.join(ROOT, "real_sandbox")
PKG = r"D:\桌面\游戏测试资源\游戏本体\Slay.the.Spire.2.v1.110.1.zip"

# 重建沙箱
if os.path.exists(SB):
    shutil.rmtree(SB)
os.makedirs(os.path.join(SB, "data_sts2_windows_x86_64"))
open(os.path.join(SB, "SlayTheSpire2.exe"), "w").write("old exe")
open(os.path.join(SB, "release_info.json"), "w").write(
    '{"commit":"41cef1ea","version":"v0.111.0","date":"2026-08-13T17:39:18-07:00"}')
open(os.path.join(SB, "data_sts2_windows_x86_64", "sts2.dll"), "w").write("old dll")
os.makedirs(os.path.join(SB, "mods", "MyMod"))
open(os.path.join(SB, "mods", "MyMod", "MyMod.json"), "w").write('{"id":"MyMod"}')
open(os.path.join(SB, "Sts2Launcher.exe"), "w").write("launcher")

print("沙箱:", SB)
print("真实包:", PKG, f"({os.path.getsize(PKG)/1024/1024:.0f} MB)")
print()

env = dict(os.environ)
env["STS2_LAUNCHER_ROOT"] = SB
env["PKG_PATH"] = PKG
env["DOTNET_SYSTEM_GLOBALIZATION_INVARIANT"] = "0"

exe = os.path.join(ROOT, "pkgbin", "PkgTests.exe")
r = subprocess.run([exe], env=env, capture_output=True, text=True, encoding="utf-8", errors="replace")
print(r.stdout)
if r.stderr.strip():
    print("STDERR:", r.stderr[:2000])
sys.exit(r.returncode)
