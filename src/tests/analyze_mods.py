"""完整分析一次游戏启动的 mod 加载结果：成功 / 失败 / 依赖错误分类统计。"""
import json
import os
import re
import sys

LOG = r"C:\Users\wky\AppData\Roaming\SlayTheSpire2\logs\godot.log"

text = open(LOG, "r", encoding="utf-8", errors="replace").read()
lines = [ln.rstrip() for ln in text.splitlines()]

loaded, failed, skipped, dep_warn, other_err = [], [], [], [], []

for ln in lines:
    m = re.search(r"Loading assembly DLL (.+)$", ln)
    if m:
        loaded.append({"stage": "dll", "path": m.group(1)})
        continue
    m = re.search(r"Loading Godot PCK (.+)$", ln)
    if m:
        loaded.append({"stage": "pck", "path": m.group(1)})
        continue
    m = re.search(r"Calling initializer method of type (\S+) for (\S+),", ln)
    if m:
        loaded.append({"stage": "init", "type": m.group(1), "mod": m.group(2)})
        continue
    m = re.search(r"Finished mod initialization for '([^']+)'", ln)
    if m:
        loaded.append({"stage": "done", "mod": m.group(1)})
        continue
    if "Skipping loading mod" in ln:
        skipped.append(ln.split("Skipping loading mod", 1)[1].split(",")[0].strip())
        continue
    if "Exception thrown when calling mod initializer" in ln:
        failed.append(ln.split("Exception thrown when calling mod initializer of type", 1)[1].split(":")[0].strip())
        continue
    if re.search(r"(?i)(does not meet|missing depend|unmet depend|satisf|dependency)", ln):
        dep_warn.append(ln)
        continue
    if re.search(r"(?i)\[(ERROR|FATAL)\]", ln):
        other_err.append(ln)

def uniq(seq):
    out, seen = [], set()
    for x in seq:
        if x not in seen:
            seen.add(x); out.append(x)
    return out

mods_inited = uniq([x["mod"] for x in loaded if x["stage"] == "init"])
mods_done = uniq([x["mod"] for x in loaded if x["stage"] == "done"])

print("=" * 90)
print(f"清单被发现: {len(re.findall('Found mod manifest file', text))}")
print(f"进入初始化: {len(mods_inited)} -> {mods_inited}")
print(f"初始化完成: {len(mods_done)} -> {mods_done}")
print(f"初始化抛错: {uniq(failed)}")
print(f"被跳过:     {uniq(skipped)}")
print("=" * 90)
print("=== 依赖相关日志 ===")
for ln in dep_warn[:25]:
    print("  ", ln[:300])
print("=" * 90)
print("=== 其它错误（前 25 条）===")
for ln in other_err[:25]:
    print("  ", ln[:300])
print("=" * 90)
print("=== 出现过的 mod 名字（去重）===")
names = uniq(re.findall(r"\[(?:INFO|WARN|ERROR)\]\s+(?:Loading|Calling|Finished|Skipping)[^\n]*?for '?([A-Za-z0-9_\-\.]+)", text))
print(" ", names)
