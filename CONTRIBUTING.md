# 贡献指南

欢迎提交 Issue 反馈问题或建议，也欢迎直接提 Pull Request。

## 反馈问题

提交 Issue 前请：

1. 确认使用的是 [Releases](https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases) 里的最新版本；
2. 搜索现有 Issues，避免重复；
3. 使用 Bug 反馈模板，尽量附上：
   - 启动器版本（设置 → 关于）与游戏版本（游戏本体页显示）；
   - 启动方式（加 Mod 运行 / 原版运行）、是否启用联机补丁；
   - 复现步骤；
   - 游戏目录下的 `launcher.log` 相关片段、报错弹窗内容或截图。

## 开发环境

- Windows 10 / 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- 构建安装器还需要 .NET Framework 4.8 引用程序集（工程里已通过 `Microsoft.NETFramework.ReferenceAssemblies` 自动提供）

## 本地构建与测试

```bat
:: 编译启动器
dotnet build src\Sts2Launcher.csproj -c Release

:: 运行测试（当前 386 项）
dotnet run --project src\tests\LauncherTests.csproj -c Release

:: 自包含单文件发布
dotnet publish src\Sts2Launcher.csproj -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

也可以使用 `src\build.bat framework` / `src\build.bat selfcontained` 一键发布（自动探测游戏目录，或用环境变量 `STS2_GAME_DIR` 指定）。

## 代码结构

| 位置 | 说明 |
| --- | --- |
| `src/MainWindow.xaml(.cs)` | 主窗口：开始 / Mod / 下载 / 游戏本体 / 设置 五个页面与全部交互逻辑 |
| `src/Models.cs` | 路径（`Paths`）、配置（`ConfigService` / `LauncherConfig`）、`ModItem` 等数据模型 |
| `src/Services.cs` | Mod 扫描（`ModScanner`）、启用/禁用（`ModToggle`）、导入（`ImportService`）、原版守卫（`VanillaGuard`）、启动器（`GameLauncher`）等 |
| `src/GamePackageService.cs` | 游戏本体包安装 / 备份 / 回滚 / 删除本体 / 删除历史备份 |
| `src/PendingModService.cs` | 游戏运行中 Mod 改动的待生效队列（退出游戏后自动应用） |
| `src/OnlinePatchService.cs` | 内置联机补丁（SteamFix）一键启用 / 关闭 |
| `src/GameCrashAnalyzer.cs` | 游戏崩溃自动分析规则 |
| `src/ImportErrorAnalyzer.cs` | Mod / 本体导入失败原因分析 |
| `src/ModDownloadService.cs` 等 | 各下载线路、更新检查、Nexus 登录、图标缓存 |
| `src/Themes/` | IconPark 图标与浅色主题（`Icons.xaml` / `LightTheme.xaml`） |
| `src/SmoothScrollViewer.cs` | 平滑滚动 `SmoothScrollViewer` / 物理模型（移植自 FluentWpfCore，MIT） |
| `src/ConfirmDialog.xaml(.cs)`、`src/ErrorAnalysisDialog.xaml(.cs)` | 自定义确认 / 提示弹窗与错误分析弹窗 |
| `src/installer/` | 安装向导（net48 WPF，内嵌 payload.zip） |
| `src/tests/` | 单元测试工程（`LauncherTests.csproj`）与 UIA / 打包验证脚本 |
| `src/tools/gen_iconpark.py` | 从 IconPark 生成 WPF 图标几何的脚本 |

## 提交约定

- 界面文案用简体中文，保持与现有风格一致。
- 提示 / 确认弹窗优先使用 `ConfirmDialog`（`Show` / `ShowInfo`）或 `ErrorAnalysisDialog`，不要新增系统 `MessageBox`，保持风格统一。
- WPF 自定义按钮模板里的 `ContentPresenter` 必须绑定 `Padding`（`Margin="{TemplateBinding Padding}"`），且 `Border.Padding` 与 `ContentPresenter.Margin` 不要同时绑定 `Padding`（会翻倍）。
- 弹窗窗口需要 `AllowsTransparency="True"` + 根 `Border` 带阴影，保持浮层层次感。
- 改动功能后同步更新测试（`src/tests/Program.cs`），确保 `LauncherTests` 全部通过。
- 发版本时同步修改 `src/Sts2Launcher.csproj` 与 `src/installer/Sts2Setup.csproj` 的 `<Version>`，并把更新报告写入 `CHANGELOG.md` 与 GitHub Releases。

## 提交 Pull Request

1. Fork 本仓库并从 `main` 拉出分支；
2. 完成修改并本地跑通构建与测试；
3. 按 PR 模板填写改动说明与验证情况；
4. 提交 PR 等待审阅。
