"""本体导入功能的黑盒验证（不碰真实游戏目录）：
在临时目录里造一个「假游戏目录」，跑 GamePackageService 的核心逻辑，
验证：保留项不被动、覆盖正确、旧残留被清理、备份可回滚。
"""
import json
import os
import shutil
import subprocess
import sys
import zipfile

ROOT = r"D:\桌面\sljt2_108814\launcher_src"
SANDBOX = r"D:\桌面\sljt2_108814\launcher_src\tests\sandbox_game"

# 1) 造一个假游戏目录
if os.path.exists(SANDBOX):
    shutil.rmtree(SANDBOX)
os.makedirs(os.path.join(SANDBOX, "data_sts2_windows_x86_64"))
open(os.path.join(SANDBOX, "SlayTheSpire2.exe"), "w").write("old exe")
open(os.path.join(SANDBOX, "SlayTheSpire2.pck"), "w").write("old pck")
open(os.path.join(SANDBOX, "release_info.json"), "w").write(
    json.dumps({"commit": "old", "version": "v0.111.0", "date": "2026-08-13"}))
open(os.path.join(SANDBOX, "data_sts2_windows_x86_64", "sts2.dll"), "w").write("old dll")
open(os.path.join(SANDBOX, "data_sts2_windows_x86_64", "legacy.dll"), "w").write("stale file")
os.makedirs(os.path.join(SANDBOX, "mods", "MyMod"))
open(os.path.join(SANDBOX, "mods", "MyMod", "MyMod.json"), "w").write("{}")
open(os.path.join(SANDBOX, "mods_disabled", "X.json"), "w").write("{}")
open(os.path.join(SANDBOX, "Sts2Launcher.exe"), "w").write("launcher")
open(os.path.join(SANDBOX, "launcher_config.json"), "w").write("{}")

# 2) 造一个本体包（新版本，含新文件，不含 legacy.dll）
PKG = r"D:\桌面\sljt2_108814\launcher_src\tests\pkg_test.zip"
root = "Slay.the.Spire.2.v1.112.0"
with zipfile.ZipFile(PKG, "w", zipfile.ZIP_DEFLATED) as z:
    z.writestr(root + "/SlayTheSpire2.exe", "new exe")
    z.writestr(root + "/SlayTheSpire2.pck", "new pck")
    z.writestr(root + "/release_info.json",
               json.dumps({"commit": "newcommit", "version": "v0.112.0", "date": "2026-09-01"}))
    z.writestr(root + "/data_sts2_windows_x86_64/sts2.dll", "new dll")
    z.writestr(root + "/data_sts2_windows_x86_64/newlib.dll", "brand new")
    z.writestr(root + "/mods/INJECTED.json", "should be skipped")
    z.writestr(root + "/Sts2Launcher.exe", "should be skipped too")

# 3) 用 C# 测试工程跑核心逻辑
print("sandbox prepared:", SANDBOX)
print("pkg:", PKG)
