using System.IO;
using System.Text;
using System.Text.Json;

namespace Sts2Launcher.Models;

/// <summary>所有路径都由启动器 exe 所在目录推导，不硬编码任何中文路径。</summary>
public static class Paths
{
    /// <summary>
    /// 启动器所在目录（即游戏根目录）。
    /// 正常运行时就是 exe 所在位置；仅自动化测试可用 STS2_LAUNCHER_ROOT 指向沙箱目录。
    /// </summary>
    public static string Root { get; } = ResolveRoot();

    private static string ResolveRoot()
    {
        var overrideRoot = Environment.GetEnvironmentVariable("STS2_LAUNCHER_ROOT");
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            try
            {
                if (Directory.Exists(overrideRoot))
                    return Path.GetFullPath(overrideRoot)
                        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch { /* 环境变量无效则回落到默认 */ }
        }
        return AppContext.BaseDirectory
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static string GameExe => Path.Combine(Root, "SlayTheSpire2.exe");
    public static string ReleaseInfo => Path.Combine(Root, "release_info.json");
    public static string ModsDir => Path.Combine(Root, "mods");
    public static string DisabledDir => Path.Combine(Root, "mods_disabled");
    public static string TempModsDir => Path.Combine(Root, "mods__sts2launcher_tmp");
    public static string ConfigPath => Path.Combine(Root, "launcher_config.json");
    public static string StatePath => Path.Combine(Root, "launcher_state.json");
    public static string LogPath => Path.Combine(Root, "launcher.log");
    /// <summary>游戏运行中记下的 Mod 改动（退出游戏后 / 下次启动时自动应用）。</summary>
    public static string PendingModsPath => Path.Combine(Root, "launcher_pending_mods.json");
    public static string ToolsDir => Path.Combine(Root, "launcher_tools");
    public static string SevenZipExe => Path.Combine(ToolsDir, "7z.exe");

    public static void EnsureDirs()
    {
        // 「原版运行」把 mods 临时改名期间，绝不能重建一个空的 mods 目录，
        // 否则游戏仍能看见 mods 目录，且退出时无法复原。
        bool vanillaActive = File.Exists(StatePath) || Directory.Exists(TempModsDir);
        if (!vanillaActive) Directory.CreateDirectory(ModsDir);
        Directory.CreateDirectory(DisabledDir);

        if (!vanillaActive)
            WriteNote(Path.Combine(ModsDir, "放置说明.txt"),
                "把 Mod 放进这个文件夹即可，游戏会自动递归扫描。\r\n" +
                "每个 Mod 至少要有一个 <mod_id>.json 清单文件（可另带 .pck / .dll），否则游戏不会识别。\r\n" +
                "也可以直接把 Mod 文件夹、.zip / .rar / .7z 压缩包、或单个 .pck / .dll / .json 拖到启动器窗口上导入。\r\n" +
                "\r\n" +
                "如果看到同目录出现一个叫 mods__sts2launcher_tmp 的文件夹，\r\n" +
                "说明上次「原版运行」异常退出、没来得及改回来：把它重命名回 mods 即可，\r\n" +
                "或在启动器里点右下角「修复目录」。\r\n");

        WriteNote(Path.Combine(DisabledDir, "放置说明.txt"),
            "在启动器里取消勾选的 Mod 会被移动到这个文件夹，游戏不会加载它们。\r\n" +
            "重新勾选即可移回 mods 文件夹。这里的内容不会被删除。\r\n");
    }

    private static void WriteNote(string path, string content)
    {
        try
        {
            if (!File.Exists(path))
                File.WriteAllText(path, content, new UTF8Encoding(true));
        }
        catch { /* 说明文件缺失不影响功能 */ }
    }
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(Paths.LogPath,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}",
                    Encoding.UTF8);
        }
        catch { /* 日志失败不能影响主流程 */ }
    }
}

public sealed class LauncherConfig
{
    public int SchemaVersion { get; set; } = 1;

    /// <summary>是否已显示过首次使用引导。旧配置缺此字段时反序列化为 false，会自动弹一次。</summary>
    public bool WelcomeShown { get; set; }

    public string RenderingDriver { get; set; } = "default";
    public string LastMode { get; set; } = "modded";

    /// <summary>用户透传给游戏的额外启动参数（空格分隔，支持双引号包裹含空格的参数）。</summary>
    public string ExtraArguments { get; set; } = "";

    /// <summary>是否已实测确认裸 nomods 参数生效。未验证时原版运行走「临时移开 mods」兜底。</summary>
    public bool NomodsArgVerified { get; set; }

    public bool UseNoModsArg { get; set; } = true;
    public bool StrictVanillaFallback { get; set; } = true;

    /// <summary>内存分配模式：auto 让系统与游戏自行管理；manual 给游戏进程设虚拟内存上限。</summary>
    public string MemoryMode { get; set; } = "auto";

    /// <summary>手动模式下游戏进程的虚拟内存上限（MB）。仅 MemoryMode=manual 且大于 0 时生效。</summary>
    public int MemoryLimitMb { get; set; } = 4096;

    /// <summary>游戏启动时额外调用的命令（经 cmd /c 执行）。默认为空，表示不调用任何命令。只影响本机启动。</summary>
    public string LaunchCommand { get; set; } = "";
    public string ImportLastDir { get; set; } = "";
    public double WindowLeft { get; set; } = -1;
    public double WindowTop { get; set; } = -1;
    public double WindowWidth { get; set; } = 920;
    public double WindowHeight { get; set; } = 660;
    public string WindowStateName { get; set; } = "Normal";
    public string ThemeAccent { get; set; } = "blue";
    public string ActivePage { get; set; } = "start";
    public string ActiveSettingsTab { get; set; } = "general";

    /// <summary>
    /// Mod 列表的用户自定义顺序（存目录名）。作为游戏加载顺序的「同级排序」：
    /// 依赖包会被自动前置，其余没有依赖关系的 Mod 之间沿用这里的先后。
    /// 只影响启动器里的列表展示，不写 settings.save，也不改游戏本体的加载行为。
    /// </summary>
    public List<string> ModOrder { get; set; } = new();

    /// <summary>
    /// 勾选 Mod 时，若它依赖的前置未安装或处于禁用状态，是否弹窗提示并可一键勾选前置。
    /// 默认关闭：不影响现有勾选行为。用户可在弹窗里选「不再提示」或在设置里关掉。
    /// </summary>
    public bool WarnMissingPrereq { get; set; } = false;

    /// <summary>
    /// Nexus Mods 个人 API Key（下载页 Nexus 线路用）。留空则该线路显示"需配置 Key"。
    /// 本机保存在 launcher_config.json，仅在请求 Nexus API 时经 apikey 头发送，不上传别处。
    /// </summary>
    public string NexusApiKey { get; set; } = "";

    /// <summary>
    /// 下载 Mod 后是否默认启用。默认 false：下载安装到 mods_disabled（游戏不加载），
    /// 用户在 Mod 页勾选才启用；true 则直接装到 mods 并启用。
    /// </summary>
    public bool DownloadEnableByDefault { get; set; } = false;

    /// <summary>
    /// Nexus 网页点下载生成的 nxm:// 限时下载链接（含 key/expires/user_id）。
    /// 免费用户下载需网站签发的凭证，API Key 本身无权下载。留空则 Nexus 线路走浏览器兜底。
    /// </summary>
    public string NexusDownloadLink { get; set; } = "";

    /// <summary>
    /// 下载详情页头图显示方式："normal"=顶部横幅完整显示（默认）；"background"=铺满整页做背景。
    /// </summary>
    public string DetailHeroMode { get; set; } = "normal";

    /// <summary>
    /// 用户自己改的 Mod 名字：键=Mod 目录名，值=显示名。
    /// 只影响启动器列表的显示，不改 Mod 目录、不改清单、不改游戏文件；
    /// 删掉对应键（或在界面里点「恢复默认名称」）即回到自动识别的名字。
    /// </summary>
    public Dictionary<string, string> ModAliases { get; set; } = new();

    /// <summary>
    /// 从站点装/更新成功时记下的「站点内容版本」（键=Mod 目录名，值=站点给的 contentVersion）。
    /// 检查更新时优先用它精确比对：值没变就是最新，变了就是站点内容换过。
    /// 没有记录（手动导入、旧版本装的）时退回到「站点更新时间 vs 本地安装时间」比对。
    /// </summary>
    public Dictionary<string, string> ModSiteVersions { get; set; } = new();
}

public static class ConfigService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static LauncherConfig Load()
    {
        try
        {
            if (File.Exists(Paths.ConfigPath))
                return JsonSerializer.Deserialize<LauncherConfig>(File.ReadAllText(Paths.ConfigPath))
                       ?? new LauncherConfig();
        }
        catch (Exception ex) { Log.Write("读取配置失败，使用默认值: " + ex.Message); }
        return new LauncherConfig();
    }

    public static void Save(LauncherConfig cfg)
    {
        try { File.WriteAllText(Paths.ConfigPath, JsonSerializer.Serialize(cfg, Options), new UTF8Encoding(false)); }
        catch (Exception ex) { Log.Write("写入配置失败: " + ex.Message); }
    }
}

public sealed class LauncherState
{
    public string OriginalPath { get; set; } = "";
    public string TempPath { get; set; } = "";
    public int GamePid { get; set; }
    public string Timestamp { get; set; } = "";
    public string Mode { get; set; } = "vanilla";
}

/// <summary>清单里的一条依赖：目标 Mod id + 可选的最低版本。</summary>
public readonly record struct ModDependency(string Id, string MinVersion);

/// <summary>Mod 类型标签：Text 为显示文字，Kind 决定配色（lib / art / content / util）。</summary>
public sealed class ModTag
{
    public string Text { get; set; } = "";
    public string Kind { get; set; } = "";
    public ModTag() { }
    public ModTag(string text, string kind) { Text = text; Kind = kind; }
}

/// <summary>
/// 列表显示名：清单里的 name 常写成「中文名 + 英文原名」（弹幕尖塔 DanmakuSpire、
/// 观者 美化版 Watcher Beautified），列表里只留中文部分，名字更短也更好扫。
/// 完全没有中文的（Minty Spire 2、MomoLib_ZS）保留原名。
/// </summary>
public static class ModNameText
{
    public static string Short(string? raw)
    {
        var name = (raw ?? "").Trim();
        if (name.Length == 0) return name;

        int first = -1, last = -1;
        for (int i = 0; i < name.Length; i++)
            if (IsChinese(name[i])) { if (first < 0) first = i; last = i; }
        if (first < 0) return name;   // 没有中文：用原名

        // 取第一个到最后一个汉字之间的部分，再剪掉首尾残留的分隔符
        var cut = name.Substring(first, last - first + 1)
                      .Trim(' ', '·', '｜', '|', '-', '—', '_', '/', '(', ')', '（', '）', '[', ']', '【', '】');
        return cut.Length == 0 ? name : cut;
    }

    /// <summary>汉字（含扩展 A 区）与「〇」；日文假名、韩文不算，避免把原名里的外文当中文留下。</summary>
    private static bool IsChinese(char c) =>
        (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || c == '〇';
}

public sealed class ModItem : System.ComponentModel.INotifyPropertyChanged
{
    public string DirName { get; set; } = "";
    public string DisplayName { get; set; } = "";

    private string _customName = "";

    /// <summary>
    /// 用户在启动器里自己改的名字（空 = 用自动识别的名字）。
    /// 改名只影响列表显示，不动 Mod 目录名、清单与游戏文件，所以改完游戏照常加载。
    /// </summary>
    public string CustomName
    {
        get => _customName;
        set
        {
            var v = (value ?? "").Trim();
            if (_customName == v) return;
            _customName = v;
            OnPropertyChanged(nameof(CustomName));
            OnPropertyChanged(nameof(HasCustomName));
            OnPropertyChanged(nameof(NameText));
            OnPropertyChanged(nameof(NameToolTip));
        }
    }

    public bool HasCustomName => _customName.Length > 0;

    /// <summary>列表里显示的名字：自己改过就用改的，否则只显示中文名（见 <see cref="ModNameText"/>）。</summary>
    public string NameText => HasCustomName ? _customName : ModNameText.Short(DisplayName);

    /// <summary>
    /// 悬浮提示：改过名的给出清单原名；名字被截短时给出完整原名；两者都不是则不显示提示（返回 null）。
    /// </summary>
    public string? NameToolTip
    {
        get
        {
            var original = DisplayName.Trim();
            if (HasCustomName) return original.Length == 0 ? null : "原名：" + original;
            return NameText == DisplayName ? null : DisplayName;
        }
    }

    public string Version { get; set; } = "";

    /// <summary>待生效标记（游戏运行中记下的改动）：如「待启用 · 退出后生效」「待安装 · 退出后生效」。</summary>
    public string PendingNote { get; set; } = "";

    /// <summary>待安装（游戏运行中暂存的导入）：对应的暂存源路径；空 = 普通已安装 Mod。</summary>
    public string PendingImportSource { get; set; } = "";

    /// <summary>
    /// 本地这份 Mod 落盘的估算时间（主清单文件的最后写入时间）。
    /// 检查更新时用来和站点的「最后更新」比：站点比它新就认为有更新。
    /// 解压安装时清单的写入时间就是安装时间，所以这个值约等于安装时间。
    /// </summary>
    public DateTime InstalledAt { get; set; }

    public bool IsEnabled { get; set; }
    public bool HasManifest { get; set; }
    public string SourceDir { get; set; } = "";

    /// <summary>列表里的方形图标：Mod 目录自带图，或下载页头图缓存；null 时 UI 画占位符。</summary>
    /// <summary>
    /// 列表里的方形图标：Mod 目录自带图，或下载页头图缓存；null 时 UI 画占位符。
    /// 头图是安装完再异步下载裁切的，落地后由 UI 线程回填这个属性，
    /// 所以必须发通知，否则列表要等下一次整体刷新才换图。
    /// </summary>
    public System.Windows.Media.ImageSource? IconImage
    {
        get => _iconImage;
        set
        {
            if (ReferenceEquals(_iconImage, value)) return;
            _iconImage = value;
            OnPropertyChanged(nameof(IconImage));
            OnPropertyChanged(nameof(HasIcon));
        }
    }

    private System.Windows.Media.ImageSource? _iconImage;

    public bool HasIcon => IconImage != null;

    /// <summary>占位符上的字：取显示名首字（英文首字母大写，中文取第一个字）。</summary>
    public string IconInitial
    {
        get
        {
            var s = (NameText ?? "").Trim();
            return s.Length == 0 ? "?" : s[0].ToString().ToUpperInvariant();
        }
    }

    /// <summary>占位符底色：按目录名固定取色，同一个 Mod 每次颜色一致。</summary>
    public System.Windows.Media.Brush IconBrush => Services.ModIconPalette.For(DirName);

    /// <summary>Mod 的唯一 id（清单里的 id 字段），用于依赖匹配。</summary>
    public string ModId { get; set; } = "";

    /// <summary>
    /// 这个目录里「所有模块清单」提供的 id → 版本。
    /// 一个 Mod 目录可以打包多个模块：BaseLib 目录里同时有 BaseLib.json 和
    /// BaseLibCompatibilityHelper.json，而 BaseLib 自己还依赖那个 Helper。
    /// 依赖是按 id 匹配的，所以目录内每个清单的 id 都要登记进来，
    /// 否则「自己带的前置」会被误判成缺少前置。
    /// 键=清单 id，值=该清单自己的版本（可能为空）。
    /// </summary>
    public Dictionary<string, string> ProvidedModules { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>本目录提供的全部 id（主清单 + 目录内的子模块清单）。</summary>
    public IEnumerable<string> ProvidedIds => ProvidedModules.Keys;

    /// <summary>依赖的 Mod id 列表（纯 id，保持向后兼容）。</summary>
    public List<string> Dependencies { get; set; } = new();

    /// <summary>结构化依赖，保留清单里声明的 min_version。</summary>
    public List<ModDependency> DependencySpecs { get; set; } = new();

    /// <summary>清单里的 affects_gameplay 标记：是否影响对局。null = 未声明。</summary>
    public bool? AffectsGameplay { get; set; }

    public string AffectsGameplayText => AffectsGameplay switch
    {
        true => "影响对局",
        false => "不影响对局",
        _ => ""
    };

    /// <summary>声明的最低游戏版本。</summary>
    public string MinGameVersion { get; set; } = "";

    /// <summary>已满足的依赖 id 列表。</summary>
    public List<string> SatisfiedDeps { get; set; } = new();

    /// <summary>未满足的依赖 id 列表。</summary>
    public List<string> MissingDeps { get; set; } = new();

    /// <summary>已安装但版本低于 min_version 的依赖（展示文案）。</summary>
    public List<string> VersionMismatchDeps { get; set; } = new();

    /// <summary>循环依赖提示（环路径）。</summary>
    public List<string> CyclicDeps { get; set; } = new();

    /// <summary>被其它已装 Mod 声明为前置 —— 即「依赖包」（来自清单 dependencies，权威）。</summary>
    public bool IsDependency { get; set; }

    /// <summary>
    /// 名字符合前置库命名惯例（以 Lib / Library 结尾，或含 Lib），即使没有其它 Mod 声明依赖它。
    /// 用来补齐 JmcModLib / MinionLib / MomoLib 这类「事实前置库」的自动标记。
    /// </summary>
    public bool IsLibraryByName { get; set; }

    /// <summary>是否被标记为前置库：被真实依赖，或按名字识别。UI 徽章/浅色底用这个。</summary>
    public bool IsPrerequisite => IsDependency || IsLibraryByName;

    /// <summary>美化包：贴图占了绝大部分体积、几乎不含脚本（换皮类 Mod）。</summary>
    public bool IsArtMod { get; set; }

    /// <summary>是否有自己的代码（dll 或 pck 里的 .cs）。没有代码的纯资源包不标「功能包」。</summary>
    internal bool HasOwnCode { get; set; }

    /// <summary>内容包：清单声明 affects_gameplay=true，修改对局玩法。</summary>
    public bool IsContentMod { get; set; }

    /// <summary>自动识别出的类型标签（前置包 / 美化包 / 内容包），供 UI 在名称前显示。</summary>
    public List<ModTag> Tags { get; set; } = new();

    public bool HasTags => Tags.Count > 0;

    /// <summary>声明本 Mod 为前置的那些 Mod 的显示名（用于悬浮说明）。</summary>
    public List<string> DependedOnBy { get; set; } = new();

    /// <summary>推算出的游戏加载顺序序号，1 起；已禁用（游戏不加载）为 0。</summary>
    public int LoadIndex { get; set; }

    public bool IsInLoadOrder => LoadIndex > 0;

    /// <summary>加载序号文本。1.9.11 起行内不再显示序号，仅保留给测试与「关于」文案复用。</summary>
    public string LoadIndexText => IsInLoadOrder ? "#" + LoadIndex : "";

    /// <summary>是否在加载顺序里（保留属性；行内徽章区已在 1.9.11 去掉）。</summary>
    public bool HasBadges => IsInLoadOrder;

    /// <summary>徽章区的悬浮说明：讲清这个顺序和「依赖包」是怎么来的。</summary>
    public string LoadOrderHint
    {
        get
        {
            var text = IsInLoadOrder ? $"推算的游戏加载顺序 #{LoadIndex}。" : "已禁用，游戏不会加载。";
            if (IsDependency)
            {
                var names = DependedOnBy.Take(4).ToList();
                text += $" 被 {string.Join("、", names)}" +
                        (DependedOnBy.Count > 4 ? " 等" : "") + " 声明为前置，会先加载。";
            }
            else if (IsLibraryByName)
            {
                text += " 名字以 Lib / Library 结尾，按命名惯例识别为前置库并自动标记。";
            }
            return text;
        }
    }

    /// <summary>游戏版本不满足（声明的最低版本高于当前游戏）。</summary>
    public bool GameVersionTooNew { get; set; }

    /// <summary>依赖未满足、前置版本过低、循环依赖或游戏版本过新，勾选后大概率加载失败。</summary>
    public bool HasProblem =>
        MissingDeps.Count > 0 || GameVersionTooNew
        || VersionMismatchDeps.Count > 0 || CyclicDeps.Count > 0;

    public string Status => HasManifest ? "" : "缺少清单";

    /// <summary>行尾常驻文字（鼠标未悬停时显示）。</summary>
    public string EnabledText => IsEnabled ? "已启用" : "未启用";

    /// <summary>悬停图标时显示的版本信息。</summary>
    public string VersionTip => string.IsNullOrWhiteSpace(Version) ? "版本未知" : "版本 " + Version;

    /// <summary>一行式提示：依赖缺失、版本过新等。</summary>
    public string ProblemLine
    {
        get
        {
            var parts = new List<string>();
            if (MissingDeps.Count > 0)
                parts.Add("缺少前置：" + string.Join("、", MissingDeps));
            if (GameVersionTooNew && !string.IsNullOrWhiteSpace(MinGameVersion))
                parts.Add($"需要游戏版本 ≥ {MinGameVersion}");
            if (VersionMismatchDeps.Count > 0)
                parts.Add("前置版本过低：" + string.Join("、", VersionMismatchDeps));
            if (CyclicDeps.Count > 0)
                parts.Add(string.Join("；", CyclicDeps));
            return string.Join("　·　", parts);
        }
    }

    public string VersionLine =>
        (string.IsNullOrEmpty(Version) ? "" : Version + " · ") +
        (IsEnabled ? "已启用" : "已禁用 · mods_disabled") +
        (string.IsNullOrEmpty(AffectsGameplayText) ? "" : " · " + AffectsGameplayText);

    // 只有 CustomName 会在列表已显示后变化（改名），其它字段都在扫描时一次算好，
    // 所以只需要为改名这一条链路发通知，列表就地刷新，不用重新扫盘。
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(name));
}

public readonly record struct ImportResult(
    string Name, bool Ok, string Message, bool MissingManifest, bool Skipped = false);

public static class GameInfo
{
    public static string Version
    {
        get
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(Paths.ReleaseInfo));
                return doc.RootElement.TryGetProperty("version", out var v)
                    ? v.GetString() ?? "未知版本" : "未知版本";
            }
            catch { return "未知版本"; }
        }
    }
}

/// <summary>游戏本体历史备份的一项，绑定到本体页的可单选列表，选中后一键切换版本。</summary>
public sealed class BackupItem : System.ComponentModel.INotifyPropertyChanged
{
    private bool _isSelected;
    public string Version { get; set; } = "";
    public string DirPath { get; set; } = "";
    public int FileCount { get; set; }
    public string DateText { get; set; } = "";
    public bool IsCurrent { get; set; }

    public string InfoLine => FileCount < 0
        ? DateText
        : $"{FileCount} 个文件" +
          (string.IsNullOrEmpty(DateText) ? "" : $"　·　{DateText}") +
          (IsCurrent ? "　·　当前已安装" : "");

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}
