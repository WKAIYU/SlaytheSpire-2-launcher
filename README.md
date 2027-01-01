# 杀戮尖塔 2 绿色版启动器（Slay the Spire 2 Launcher）

[![Release](https://img.shields.io/github/v/release/WKAIYU/SlaytheSpire-2-launcher?label=release)](https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases)
[![Downloads](https://img.shields.io/github/downloads/WKAIYU/SlaytheSpire-2-launcher/total)](https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases)
[![Stars](https://img.shields.io/github/stars/WKAIYU/SlaytheSpire-2-launcher)](https://github.com/WKAIYU/SlaytheSpire-2-launcher/stargazers)
![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11-0078D4)
![.NET](https://img.shields.io/badge/.NET-10-512BD4)
![Language](https://img.shields.io/github/languages/top/WKAIYU/SlaytheSpire-2-launcher)

面向《Slay the Spire 2》绿色版（免安装版）的 Windows 桌面启动器，使用 WPF / .NET 10 开发、单文件发布。用来管理游戏本体与 Mod、浏览和下载 Mod、一键开关联机补丁，并在启动失败或游戏崩溃时给出结构化的原因分析。

> 仅用于学习与交流，请支持正版游戏。仓库不提供游戏本体，请自备本体包。

**快速链接**：[下载最新版本](https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases) · [更新报告](https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases) · [CHANGELOG](CHANGELOG.md) · [问题反馈](https://github.com/WKAIYU/SlaytheSpire-2-launcher/issues) · [贡献指南](CONTRIBUTING.md) · [使用说明](docs/启动器使用说明.txt)

![开始页](docs/screenshots/start.png)

## 功能特性

- **游戏启动**：原版运行 / 加 Mod 运行；渲染驱动切换（D3D12 / Vulkan / OpenGL3 / 默认）；额外启动参数与启动期命令；可选内存上限（Job Object）。
- **Mod 管理**
  - 自动识别清单与依赖，标出前置包 / 美化包 / 内容包 / 功能包；缺前置、前置版本过低、循环依赖、游戏版本不满足都会直接提示。
  - 勾选启用 / 禁用（在 `mods` 与 `mods_disabled` 间移动）；拖拽或上下箭头调整同层级顺序；重命名（只改显示名，不动目录与清单）；删除。
  - 加载诊断：对照游戏日志显示每个 Mod 的实际加载结果。
  - **游戏运行中也能管理 Mod**：改动先记入待生效队列（`launcher_pending_mods.json`），界面立刻显示新状态，退出游戏后自动写回磁盘；中途关掉启动器，下次启动或下次启动游戏前自动补上。
- **Mod 下载**：内置下载页，支持尖塔补给站 / Nexus Mods / 3DM / 玩家动力 多线路，带线路自检、搜索、分页、详情与头图；支持顺序下载队列与下载管理浮层。
- **检查更新**：Mod 行内「更新」按钮（先查尖塔补给站，再查 Nexus），弹窗对比版本并可直接下载安装；启动器自身也支持检查更新。
- **游戏本体**：导入本体包（zip / rar / 7z / 文件夹 / 拖入），覆盖前自动备份；历史备份可回滚、可切换版本、可单独删除；支持删除当前已安装的本体；一键校验完整性。
- **崩溃与报错分析**：游戏异常退出时自动分析原因（Steam 组件缺失 / Steam 初始化崩溃 / 栈溢出 / .NET 运行时崩溃 / 内存不足 / DLL 缺失或位数不匹配 / 清单 JSON 损坏 / 存档损坏 / 缺前置 / 磁盘权限 / 渲染驱动 / Mod 冲突 / 本体文件缺失 / 退出码兜底等），导入 Mod 或本体失败也会给出原因与建议。
- **联机补丁（SteamFix 新版）**：补丁文件随启动器内置，设置 → 通用 里可一键启用 / 一键关闭，操作前自动备份被覆盖 / 被移除的文件。
- **存档与用户数据**：存档导出 / 导入（自动备份）、一键解锁角色与图鉴、用户数据整体备份与恢复。
- **其它**：主题色切换、平滑滚动、自定义弹窗、代理 DLL 劫持自保护（`NativePreload`）、哈希 / GUID 目录名自动改名、桌面快捷方式修复、启动期路径自检等。

| Mod 管理 | 游戏本体 |
| --- | --- |
| ![Mod 管理](docs/screenshots/mods.png) | ![游戏本体](docs/screenshots/game.png) |

## 下载安装

前往 [Releases](https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases) 下载最新版本：

- **安装包** `StS2Launcher-<版本>-Setup.exe`：安装向导，可选择安装位置，并创建桌面 / 开始菜单快捷方式。
- **便携版** `StS2Launcher-<版本>-Portable.zip`：解压即用。

两者都自带 7-Zip 组件，自包含单文件发布，不需要另外安装 .NET 运行时。

## 使用

1. 把启动器放到游戏根目录（与 `SlayTheSpire2.exe` 同级），或者打开后在「游戏本体」页导入本体包。
2. 把 Mod 放进 `mods\` 目录（或直接拖到启动器窗口上 / 在「下载」页下载安装），在「Mod」页勾选要启用的 Mod。
3. 回到「开始」页，点「加 Mod 运行」或「原版运行」。
4. 更多说明见 [docs/启动器使用说明.txt](docs/启动器使用说明.txt)，或启动器里的「使用说明」按钮。

> 首次使用 Nexus 线路登录时需要系统已安装 Microsoft Edge WebView2 Runtime（Win10/11 一般自带）。

## 更新报告

每个版本的更新报告发布在 [Releases](https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases) 的版本说明里，同时在仓库 [CHANGELOG.md](CHANGELOG.md) 留档。

## 目录结构

```
.
├─ README.md
├─ CHANGELOG.md                 历次更新报告
├─ docs/
│  ├─ screenshots/              README 截图
│  ├─ 启动器使用说明.txt
│  └─ 首次使用.txt
└─ src/
   ├─ *.cs / *.xaml / *.csproj  启动器源码（WPF，.NET 10）
   ├─ Themes/                   IconPark 图标与浅色主题
   ├─ SmoothScrollViewer.cs     平滑滚动（移植自 FluentWpfCore，MIT）
   ├─ onlinepatch/              随包内置的联机补丁文件（嵌入资源）
   ├─ vendor/                   7-Zip 组件（LGPL，用于解压 rar / 7z）
   ├─ installer/                安装向导（net48 WPF）
   ├─ tests/                    单元测试工程、控制台测试工程与 UIA 验证脚本
   ├─ tools/                    IconPark 图标生成脚本
   └─ build.bat                 构建脚本
```

## 从源码构建

需要 Windows 与 .NET 10 SDK。

自包含单文件（推荐，体积大但不需要用户装 .NET）：

```bat
dotnet publish src\Sts2Launcher.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

轻量单文件（需要用户本机有 .NET 10 桌面运行时）：

```bat
dotnet publish src\Sts2Launcher.csproj -c Release -r win-x64 --self-contained false ^
  -p:PublishSingleFile=true -p:DebugType=none -o publish
```

也可以用 `src\build.bat framework` 或 `src\build.bat selfcontained` 一键发布（脚本会自动探测游戏目录，也可用环境变量 `STS2_GAME_DIR` 指定）。

**安装器**：把发布目录（`Sts2Launcher.exe`、`launcher_tools\`、说明文档）打成 `src\installer\payload.zip`，再执行：

```bat
dotnet build src\installer\Sts2Setup.csproj -c Release
```

产物为 `src\installer\bin\Release\net48\StS2Setup.exe`。

**测试**：

```bat
dotnet run --project src\tests\LauncherTests.csproj -c Release
```

## 关键词 / 搜索标签

**GitHub Topics**：`slay-the-spire-2` · `slay-the-spire` · `slaythespire2` · `sts2` · `launcher` · `game-launcher` · `mod-manager` · `mod-loader` · `mod-downloader` · `modding` · `steamfix` · `wpf` · `dotnet` · `csharp` · `windows` · `desktop-app` · `godot` · `game-tool`

**中文搜索关键词**：杀戮尖塔 2 启动器、杀戮尖塔2 绿色版、杀戮尖塔 2 免安装版启动器、尖塔 2 Mod 管理器、尖塔 2 Mod 下载、
Mod 启用禁用、Mod 排序、Mod 依赖前置库、Mod 检查更新、Mod 冲突、本体包导入、本体备份回滚、本体删除、历史备份删除、
联机补丁一键开关、SteamFix、Sts2NetFix、崩溃分析、报错分析、存档备份、用户数据备份、桌面快捷方式、Windows 启动器。

## 说明与致谢

- 解压 `.rar / .7z` 使用 [7-Zip](https://www.7-zip.org/)（LGPL），许可文件见 `src/vendor/`。
- 界面图标基于字节跳动开源图标库 [IconPark](https://github.com/bytedance/IconPark)（Apache-2.0）。
- 平滑滚动基于 [FluentWpfCore](https://github.com/TwilightLemon/FluentWpfCore)（MIT）的 `SmoothScrollViewer`「视觉层 / 逻辑层分离」方案，已移植精简到 `src/SmoothScrollViewer.cs` 并保留原 MIT 版权声明。
- 感谢 AI 在开发过程中的协助。
