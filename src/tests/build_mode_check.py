"""构建形态切换静态验收（1.3.0 第 8 条）。

不真的跑 self-contained 发布（会产生 80-150 MB 产物），只核对 build.bat 的
六项约定；实际发布可用性由 `dotnet publish --self-contained true` 单独验证。
判定项：
  * 全 CRLF、无 BOM（脚本既有约定）
  * 默认 mode=framework，且识别 selfcontained / sc 别名
  * 两条 publish 命令齐全，framework 用 false、self-contained 用 true + 压缩
  * 两种模式各自独立的 OUT 目录，互不覆盖
  * self-contained 分支不覆盖游戏根目录的 Sts2Launcher.exe
  * 主 exe 复制仍单独判 errorlevel（旧修复不能被回归）
用法: python build_mode_check.py
"""
import os
import sys

BAT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "build.bat")
BAT = os.path.abspath(BAT)

results = []


def check(name, ok, detail=""):
    results.append(bool(ok))
    print(("  PASS  " if ok else "  FAIL  ") + name + (("   | " + detail) if detail else ""))


def main():
    if not os.path.isfile(BAT):
        print("build.bat not found: " + BAT)
        return 1
    raw = open(BAT, "rb").read()
    text = raw.decode("utf-8")

    crlf = raw.count(b"\r\n")
    bare_lf = raw.count(b"\n") - crlf
    check("build.bat 全 CRLF 且无 BOM",
          bare_lf == 0 and not raw.startswith(b"\xef\xbb\xbf"),
          "CRLF=%d bareLF=%d" % (crlf, bare_lf))

    check("默认形态是 framework，且识别 selfcontained / sc",
          'if not defined MODE set "MODE=framework"' in text
          and '/i "%MODE%"=="selfcontained"' in text
          and '/i "%MODE%"=="sc"' in text)

    check("两条 publish 命令齐全且标志正确",
          "--self-contained false -p:PublishSingleFile=true" in text
          and "--self-contained true -p:PublishSingleFile=true" in text
          and "-p:EnableCompressionInSingleFile=true" in text)

    check("两种形态各自独立 OUT 目录",
          'set "OUT=%TEMP%\\sts2launcher_publish"' in text
          and 'set "OUT=%TEMP%\\sts2launcher_publish_sc"' in text
          and text.count('set "OUT=') == 2)

    check("self-contained 不覆盖游戏根目录 exe",
          'self_contained\\Sts2Launcher.exe' in text
          and "was NOT overwritten" in text
          and 'goto :copy_sc' in text)

    check("主 exe 复制仍单独判 errorlevel",
          "if errorlevel 1 (" in text
          and "Could not overwrite Sts2Launcher.exe" in text)

    return 0 if all(results) else 1


if __name__ == "__main__":
    sys.exit(main())
