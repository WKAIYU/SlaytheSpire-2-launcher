using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

public static class PathSafety
{
    public static bool IsSafeRelative(string root, string rel)
    {
        if (string.IsNullOrWhiteSpace(rel)) return false;
        if (Path.IsPathRooted(rel)) return false;
        if (rel.Contains("..", StringComparison.Ordinal)) return false;
        if (rel.IndexOf(':') >= 0) return false;
        if (rel.Any(char.IsControl)) return false;
        foreach (char c in rel)
            if (c is '<' or '>' or '|' or '"' or '?' or '*') return false;

        var full = Path.GetFullPath(Path.Combine(root, rel));
        var rootFull = Path.GetFullPath(root).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase);
    }

    public static string SanitizeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();
        foreach (char c in name)
            sb.Append(invalid.Contains(c) || c is '<' or '>' or '|' or '"' or '?' or '*' ? '_' : c);
        var result = sb.ToString().Trim().TrimEnd('.', ' ');
        return string.IsNullOrWhiteSpace(result) ? "imported_mod" : result;
    }

    public static bool IsUnder(string candidate, string parent)
    {
        var c = Path.GetFullPath(candidate).TrimEnd('\\', '/');
        var p = Path.GetFullPath(parent).TrimEnd('\\', '/');
        return c.Equals(p, StringComparison.OrdinalIgnoreCase)
               || c.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 名字是否属于「看不出来是什么」的那类：GUID / SHA 之类的纯十六进制、
    /// 或者一长串纯数字（下载站给的 id）。这类名字当 Mod 目录名就跟乱码一样。
    /// </summary>
    internal static bool LooksLikeNoiseName(string? name)
    {
        var s = (name ?? "").Trim();
        if (s.Length == 0) return true;
        if (s.Length >= 16 && s.All(Uri.IsHexDigit)) return true;      // GUID / MD5
        if (s.Length >= 10 && s.All(char.IsDigit)) return true;        // 纯数字 id
        return false;
    }

    public static string UniquePath(string path)
    {
        if (!Directory.Exists(path) && !File.Exists(path)) return path;
        for (int i = 2; i < 1000; i++)
        {
            var candidate = $"{path}_{i}";
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }
        return path + "_" + Guid.NewGuid().ToString("N")[..6];
    }
}

public static class ModScanner
{
    private static readonly string[] NameKeys = { "name", "title", "display_name", "id", "mod_id" };
    private static readonly string[] VersionKeys = { "version", "mod_version" };

    /// <summary>
    /// 目录名开头的标识符：BaseLib.v3.4.8 → BaseLib，RitsuLib 0.107.1 → RitsuLib。
    /// 用来判断目录里哪个 json 是这个 Mod 的「主清单」。
    /// </summary>
    private static string HeadIdentifier(string dirName)
    {
        var m = System.Text.RegularExpressions.Regex.Match(
            dirName ?? "", @"^([A-Za-z][A-Za-z0-9_]*)");
        return m.Success ? m.Groups[1].Value : (dirName ?? "");
    }

    /// <summary>
    /// 主清单排序权重（越小越优先）：
    /// 0 = 文件名就是目录标识（BaseLib.json）
    /// 1 = 文件名以目录标识开头（BaseLibCompatibilityHelper.json）
    /// 2 = 其它（子目录里的配置 / 语言文件）
    /// 同一档里再由调用方按文件名长度排，保证 BaseLib.json 排在 BaseLibCompatibilityHelper.json 前面。
    /// </summary>
    private static int ManifestRank(string file, string head)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        if (head.Length > 0 && stem.Equals(head, StringComparison.OrdinalIgnoreCase)) return 0;
        if (head.Length > 0 && stem.StartsWith(head, StringComparison.OrdinalIgnoreCase)) return 1;
        return 2;
    }

    /// <summary>清单声明的模块 id（id 优先，兼容 pck_name）。</summary>
    private static string ReadManifestId(JsonElement root)
    {
        if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
            return (idEl.GetString() ?? "").Trim();
        if (root.TryGetProperty("pck_name", out var pk) && pk.ValueKind == JsonValueKind.String)
            return (pk.GetString() ?? "").Trim();
        return "";
    }

    /// <summary>清单声明的版本号，取不到返回空串。</summary>
    private static string ReadManifestVersion(JsonElement root)
    {
        foreach (var key in VersionKeys)
            if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(v.GetString()))
                return v.GetString()!;
        return "";
    }

    public static List<ModItem> Scan()
    {
        Paths.EnsureDirs();
        var result = new List<ModItem>();
        foreach (var (dir, enabled) in new[] { (Paths.ModsDir, true), (Paths.TempModsDir, true), (Paths.DisabledDir, false) })
        {
            if (!Directory.Exists(dir)) continue; // 原版运行期间 mods 被临时移开
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                try { result.Add(Identify(sub, enabled)); }
                catch (Exception ex) { Log.Write($"扫描 {sub} 失败: {ex.Message}"); }
            }
        }

        // 用户在启动器里保存的顺序作为「同级排序」的基准；没排过的按名称排在后面。
        // 下面 ModLoadOrder.Apply 会再用依赖关系校正，把前置库自动提到前面。
        // 全程只改列表展示，不写 settings.save，也不改游戏本体的加载行为。
        var cfg = ConfigService.Load();
        var rank = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < cfg.ModOrder.Count; i++) rank.TryAdd(cfg.ModOrder[i], i);

        // 用户自己改过的名字（键=目录名）：必须在排序前套上，列表才按「看得见的名字」排。
        if (cfg.ModAliases is { Count: > 0 })
            foreach (var m in result)
                if (cfg.ModAliases.TryGetValue(m.DirName, out var alias) && !string.IsNullOrWhiteSpace(alias))
                    m.CustomName = alias;

        var list = result.OrderByDescending(x => x.IsEnabled)
            .ThenBy(x => rank.TryGetValue(x.DirName, out var i) ? i : int.MaxValue)
            .ThenBy(x => x.NameText, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        ResolveDependencies(list);
        // 镜像游戏的加载顺序：依赖包自动前置，同级之间沿用上面排好的基准顺序。
        var ordered = ModLoadOrder.Apply(list);
        foreach (var m in ordered) BuildTags(m);
        // 列表图标：目录自带图 → 下载页头图缓存 → 交给 UI 画占位符
        foreach (var m in ordered) ModIconService.Attach(m);
        return ordered;
    }

    /// <summary>
    /// 按识别结果组装类型标签：前置包 / 美化包 / 内容包 / 功能包。
    ///
    /// 优先级说明：
    /// · 前置库优先归类为前置包——HonkaiLib 这类「带素材的前置库」不再重复标美化包，
    ///   否则一屏里全是双标签，反而看不出它是被依赖的库。
    /// · 内容包来自清单声明（affects_gameplay），可以和美化包/前置包并存。
    /// · 功能包是兜底：有代码，但既不是库、也没有大量贴图、清单也没声明影响对局
    ///   （快速重启、Minty Spire 这类 QoL 工具）。
    /// </summary>
    internal static void BuildTags(ModItem m)
    {
        m.Tags.Clear();
        if (m.IsPrerequisite) m.Tags.Add(new ModTag("前置包", "lib"));
        else if (m.IsArtMod) m.Tags.Add(new ModTag("美化包", "art"));
        if (m.IsContentMod) m.Tags.Add(new ModTag("内容包", "content"));
        else if (!m.IsPrerequisite && !m.IsArtMod && m.HasOwnCode)
            m.Tags.Add(new ModTag("功能包", "util"));
    }

    /// <summary>在内存列表里移动一个 Mod，供拖拽 / 上下移按钮做「纯本地预览」。</summary>
    public static bool Move(IList<ModItem> list, int from, int to)
    {
        if (from < 0 || to < 0 || from >= list.Count || to >= list.Count || from == to) return false;
        if (list is System.Collections.ObjectModel.ObservableCollection<ModItem> observable)
        {
            observable.Move(from, to);
            return true;
        }
        var item = list[from];
        list.RemoveAt(from);
        list.Insert(to, item);
        return true;
    }

    /// <summary>
    /// 解析依赖：把清单里的 dependencies 与当前已安装的 Mod 比对，检查
    /// ① 前置缺失 ② 前置版本低于 min_version ③ 循环依赖 ④ 游戏版本过旧。
    /// 游戏会用拓扑排序保证前置先加载；这里做的是启动前的提前预警。
    /// </summary>
    private static void ResolveDependencies(List<ModItem> mods)
    {
        // 依赖以 id 匹配；没有声明 id 的 Mod 用目录名兜底。
        // 与 ModLoadOrder 共用同一套索引规则，避免顺序推算和依赖判定各说各话。
        var byId = ModLoadOrder.BuildIdIndex(mods);

        var gameVersion = GameInfo.Version;
        foreach (var m in mods)
        {
            m.MissingDeps.Clear();
            m.SatisfiedDeps.Clear();
            m.VersionMismatchDeps.Clear();
            m.CyclicDeps.Clear();

            foreach (var dep in m.DependencySpecs.Count > 0
                         ? m.DependencySpecs
                         : m.Dependencies.Select(d => new ModDependency(d, "")).ToList())
            {
                if (!byId.TryGetValue(dep.Id, out var target))
                {
                    m.MissingDeps.Add(dep.Id);
                    continue;
                }
                m.SatisfiedDeps.Add(dep.Id);

                // 只在两边都有版本号时判定，避免空版本号被误判成「过低」。
                // 版本取「提供这个 id 的那个清单」的版本：BaseLib 目录里带的
                // BaseLibCompatibilityHelper 是 v0.0.0，不能拿 BaseLib 的 v3.4.8 顶替。
                var targetVersion = ModLoadOrder.VersionOf(target, dep.Id);
                if (string.IsNullOrWhiteSpace(dep.MinVersion) || string.IsNullOrWhiteSpace(targetVersion))
                    continue;
                try
                {
                    if (CompareModVersions(targetVersion, dep.MinVersion) < 0)
                        m.VersionMismatchDeps.Add(
                            $"{dep.Id}（需要 ≥ {dep.MinVersion}，已装 {targetVersion}）");
                }
                catch { /* 版本号格式异常时不误报 */ }
            }

            if (!string.IsNullOrWhiteSpace(m.MinGameVersion))
            {
                try
                {
                    m.GameVersionTooNew =
                        GamePackageService.CompareVersions(gameVersion, m.MinGameVersion) < 0;
                }
                catch { m.GameVersionTooNew = false; }
            }
        }

        MarkCycles(mods, byId);
    }

    /// <summary>
    /// 比较 Mod 自己的版本号（形如 1.0.0 / 3.3.2 / v2.1）。
    /// 不能复用 GamePackageService.CompareVersions —— 那个只比「次版本.补丁」，
    /// 是为 v0.107.1 这类游戏版本写的，会把 1.0.0 与 2.0.0 误判为相等。
    /// </summary>
    private static int CompareModVersions(string a, string b)
    {
        static int[] Parse(string s)
        {
            s = (s ?? "").Trim().TrimStart('v', 'V');
            var main = s.Split('-')[0].Split('.');
            var nums = new int[Math.Max(main.Length, 3)];
            for (int i = 0; i < main.Length && i < nums.Length; i++)
                nums[i] = int.TryParse(main[i].Trim(), out var n) ? n : 0;
            return nums;
        }

        var x = Parse(a);
        var y = Parse(b);
        for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            int xi = i < x.Length ? x[i] : 0;
            int yi = i < y.Length ? y[i] : 0;
            if (xi != yi) return xi.CompareTo(yi);
        }
        return 0;
    }

    /// <summary>DFS 三色标记找依赖环；环上每个 Mod 都记一条可读的环路径。</summary>
    private static void MarkCycles(List<ModItem> mods, Dictionary<string, ModItem> byId)
    {
        var edges = new Dictionary<ModItem, List<ModItem>>();
        foreach (var m in mods)
        {
            var next = new List<ModItem>();
            foreach (var dep in m.Dependencies)
                if (byId.TryGetValue(dep, out var t) && !ReferenceEquals(t, m) && !next.Contains(t))
                    next.Add(t);
            edges[m] = next;
        }

        var state = new Dictionary<ModItem, int>();   // 0 未访问 / 1 访问中 / 2 已完成
        var path = new List<ModItem>();

        string NameOf(ModItem m) => string.IsNullOrWhiteSpace(m.ModId) ? m.DirName : m.ModId;

        void Dfs(ModItem m)
        {
            state[m] = 1;
            path.Add(m);
            foreach (var t in edges[m])
            {
                int s = state.TryGetValue(t, out var v) ? v : 0;
                if (s == 0) Dfs(t);
                else if (s == 1)
                {
                    int i = path.IndexOf(t);
                    if (i < 0) continue;
                    var cycle = path.Skip(i).ToList();
                    var text = "循环依赖：" + string.Join(" → ", cycle.Select(NameOf).Append(NameOf(t)));
                    foreach (var n in cycle)
                        if (!n.CyclicDeps.Contains(text)) n.CyclicDeps.Add(text);
                }
            }
            path.RemoveAt(path.Count - 1);
            state[m] = 2;
        }

        foreach (var m in mods)
            if (!state.ContainsKey(m)) Dfs(m);
    }

    /// <summary>文件最后写入时间；读不到就返回 MinValue（当作「时间未知」）。</summary>
    private static DateTime SafeWriteTime(string file)
    {
        try { return File.GetLastWriteTime(file); }
        catch { return DateTime.MinValue; }
    }

    /// <summary>目录创建时间；读不到就返回 MinValue。</summary>
    private static DateTime SafeDirTime(string dir)
    {
        try { return Directory.GetCreationTime(dir); }
        catch { return DateTime.MinValue; }
    }

    public static ModItem Identify(string dir, bool enabled)
    {        string[] jsons = Array.Empty<string>();
        try
        {
            var head = HeadIdentifier(Path.GetFileName(dir));
            jsons = Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories)
                .OrderBy(f => ManifestRank(f, head))     // 主清单优先，避免把子模块清单当成主清单
                .ThenBy(f => Path.GetFileName(f).Length) // BaseLib.json 早于 BaseLibCompatibilityHelper.json
                .Take(8).ToArray();
        }
        catch (Exception ex) { Log.Write($"读取清单列表失败 {dir}: {ex.Message}"); }

        var display = Path.GetFileName(dir);
        var version = "";
        var modId = "";
        var deps = new List<string>();
        var depSpecs = new List<ModDependency>();
        bool? affectsGameplay = null;
        var minGame = "";
        var description = "";

        // 一个 Mod 目录里可以有多个模块清单：BaseLib 目录里就同时有 BaseLib.json 与
        // BaseLibCompatibilityHelper.json，BaseLib 自己还依赖那个 Helper。
        // 依赖按 id 匹配，所以目录内每个清单的 id 都要登记，否则「自己带的前置」会被误报成缺少前置。
        var provided = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var primaryDone = false;
        var primaryJson = "";

        foreach (var json in jsons)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(json));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) continue;
                var root = doc.RootElement;

                // ① 每个清单都登记 id（含目录里的子模块清单），带上它自己的版本。
                var fileId = ReadManifestId(root);
                if (fileId.Length > 0 && !provided.ContainsKey(fileId))
                    provided[fileId] = ReadManifestVersion(root);

                // ② 只有主清单提供展示字段（名称 / 版本 / 依赖 / 标签依据）。
                if (primaryDone) continue;
                primaryDone = true;
                primaryJson = json;

                foreach (var key in NameKeys)
                    if (root.TryGetProperty(key, out var n) && n.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(n.GetString()))
                    { display = n.GetString()!; break; }
                foreach (var key in VersionKeys)
                    if (root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(v.GetString()))
                    { version = v.GetString()!; break; }

                // 清单 id（游戏用它做依赖匹配，优先于目录名）
                modId = fileId;

                // 依赖：形如 ["BaseLib"] 或 [{ "id": "BaseLib", "min_version": "3.3.0" }]
                if (root.TryGetProperty("dependencies", out var depEl) && depEl.ValueKind == JsonValueKind.Array)
                    foreach (var d in depEl.EnumerateArray())
                    {
                        string depId = "", depMin = "";
                        if (d.ValueKind == JsonValueKind.String) depId = d.GetString() ?? "";
                        else if (d.ValueKind == JsonValueKind.Object)
                        {
                            if (d.TryGetProperty("id", out var di) && di.ValueKind == JsonValueKind.String)
                                depId = di.GetString() ?? "";
                            if (d.TryGetProperty("min_version", out var mv) && mv.ValueKind == JsonValueKind.String)
                                depMin = mv.GetString() ?? "";
                        }
                        if (string.IsNullOrWhiteSpace(depId)) continue;
                        deps.Add(depId);
                        depSpecs.Add(new ModDependency(depId, depMin));
                    }

                // 是否影响对局：游戏清单约定为布尔，也兼容字符串 "true" / "false"
                if (root.TryGetProperty("affects_gameplay", out var ag))
                {
                    if (ag.ValueKind == JsonValueKind.True) affectsGameplay = true;
                    else if (ag.ValueKind == JsonValueKind.False) affectsGameplay = false;
                    else if (ag.ValueKind == JsonValueKind.String
                             && bool.TryParse(ag.GetString(), out var agBool)) affectsGameplay = agBool;
                }

                // 最低游戏版本
                if (root.TryGetProperty("min_game_version", out var mg) && mg.ValueKind == JsonValueKind.String)
                    minGame = mg.GetString() ?? "";

                // 描述：只用于判断是不是「换皮/美化」类 Mod（关键词），不在列表里显示
                if (root.TryGetProperty("description", out var de) && de.ValueKind == JsonValueKind.String)
                    description = de.GetString() ?? "";
            }
            catch { /* 清单不是合法 JSON：保持 fallback，不猜结构 */ }
        }

        // 主清单没声明 id 时，至少把目录名当作它提供的 id，保证自己能被别人依赖。
        if (provided.Count == 0)
            provided[modId.Length > 0 ? modId : Path.GetFileName(dir)] = version;

        var isArtMod = DetectArtMod(dir, display, description, out var hasOwnCode);

        return new ModItem
        {
            DirName = Path.GetFileName(dir),
            DisplayName = display,
            Version = version,
            InstalledAt = primaryJson.Length > 0 ? SafeWriteTime(primaryJson) : SafeDirTime(dir),
            IsEnabled = enabled,
            HasManifest = jsons.Length > 0,
            SourceDir = dir,
            ModId = modId,
            ProvidedModules = provided,
            Dependencies = deps.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            DependencySpecs = depSpecs.Distinct().ToList(),
            AffectsGameplay = affectsGameplay,
            MinGameVersion = minGame,
            IsContentMod = affectsGameplay == true,
            IsArtMod = isArtMod,
            HasOwnCode = hasOwnCode
        };
    }

    /// <summary>图片类扩展名。Godot 打包后贴图是 .ctex，所以两者都要算。</summary>
    internal static bool IsImageExt(string ext) =>
        ext is ".ctex" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".svg" or ".tga" or ".bmp" or ".gif";

    /// <summary>美化包关键词（名字或清单描述里出现即视为强信号）。</summary>
    private static readonly string[] ArtKeywords =
    {
        "美化", "娘化", "贴图", "卡面", "立绘", "皮肤", "头像", "壁纸", "美术",
        "skin", "texture", "reskin", "beautif", "cute", "anime", "portrait", "artwork", "art pack", "replacement"
    };

    /// <summary>
    /// 识别「美化包」：Mod 的贴图占了绝大部分体积、几乎没有自己的脚本，即「换皮」类 Mod。
    ///
    /// 为什么不能只数图片文件：Godot 会把贴图打进 .pck（导入后是 .ctex），
    /// 目录里一个 .png 都没有，但 pck 里可能是几十 MB 的贴图。所以这里要读 .pck 的
    /// 文件表（只读目录区，不解包、不读贴图数据），统计图片条目数和字节占比。
    ///
    /// 判定用打分（阈值 6 分），各信号独立加分，避免单一指标误判：
    ///   · 贴图体积（3MB/10MB）与占 pck 字节比（60%/85%）
    ///   · 自己的 dll 体积（0 / ≤200KB）—— 换皮 Mod 的代码通常只有几十 KB
    ///   · pck 内 .cs 脚本条目数（0 / ≤20）—— 功能 Mod 会有成百个脚本
    ///   · 名称/描述关键词（美化、娘化、skin…）
    ///   · 散落图片兜底（没有 pck 的老式 Mod 直接走旧规则）
    /// </summary>
    internal static bool DetectArtMod(string dir, string displayName = "", string description = "")
        => DetectArtMod(dir, displayName, description, out _);

    /// <summary>
    /// 同上，并顺带回报「这个 Mod 有没有自己的代码」——没有代码、也没大量贴图的目录
    /// （纯资源/纯清单）不标功能包，避免把空壳目录也算成功能。
    /// </summary>
    internal static bool DetectArtMod(string dir, string displayName, string description, out bool hasOwnCode)
    {
        hasOwnCode = false;
        try
        {
            long dllBytes = 0;
            int totalFiles = 0, looseImages = 0;
            var pcks = new List<string>();
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                totalFiles++;
                var ext = Path.GetExtension(f).ToLowerInvariant();
                if (ext == ".dll") dllBytes += SafeFileSize(f);
                else if (ext == ".pck") pcks.Add(f);
                else if (IsImageExt(ext)) looseImages++;
                if (totalFiles >= 4000) break;
            }

            long imageBytes = 0, pckBytes = 0;
            int imageCount = 0, scriptCount = 0, parsedPck = 0;
            foreach (var pck in pcks)
            {
                var s = PckDirectory.Read(pck);
                if (!s.Parsed) continue;
                parsedPck++;
                pckBytes += s.TotalBytes;
                imageBytes += s.ImageBytes;
                imageCount += s.ImageCount;
                scriptCount += s.ScriptCount;
            }

            // 没有可解析的 pck（贴图散在目录里）：沿用「图片文件占多数」的旧规则。
            hasOwnCode = dllBytes > 0 || scriptCount > 0;
            if (parsedPck == 0)
                return totalFiles >= 8 && looseImages >= 5 && looseImages * 100 / totalFiles >= 50;

            double share = pckBytes > 0 ? (double)imageBytes / pckBytes : 0;
            int score = 0;
            if (imageBytes >= 3L * 1024 * 1024) score += 2;
            if (imageBytes >= 10L * 1024 * 1024) score += 1;
            if (share >= 0.60) score += 1;
            if (share >= 0.85) score += 1;
            if (dllBytes == 0) score += 2;
            else if (dllBytes <= 200 * 1024) score += 1;
            if (scriptCount == 0) score += 2;
            else if (scriptCount <= 20) score += 1;
            if (HasArtKeyword(displayName + " " + description)) score += 2;
            if (looseImages >= 5 && looseImages * 100 / Math.Max(totalFiles, 1) >= 50) score += 1;
            if (imageCount < 5) score -= 3;   // 几乎没有贴图，不可能是美化包
            return score >= 6;
        }
        catch { return false; }
    }

    private static bool HasArtKeyword(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var lower = text.ToLowerInvariant();
        return ArtKeywords.Any(k => lower.Contains(k, StringComparison.Ordinal));
    }

    private static long SafeFileSize(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    public static bool HasManifest(string dir)
    {
        try { return Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories).Any(); }
        catch { return false; }
    }

    public static List<string> Conflicts()
    {
        Paths.EnsureDirs();
        if (!Directory.Exists(Paths.ModsDir) || !Directory.Exists(Paths.DisabledDir))
            return new List<string>();
        var a = Directory.EnumerateDirectories(Paths.ModsDir)
            .Select(Path.GetFileName).Where(x => x != null).Select(x => x!).ToList();
        var b = Directory.EnumerateDirectories(Paths.DisabledDir)
            .Select(Path.GetFileName).Where(x => x != null).Select(x => x!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return a.Where(x => b.Contains(x)).ToList();
    }
}

/// <summary>
/// 只读 Godot .pck 的文件表，统计图片/脚本条目。用于判断 Mod 是「换贴图」还是「加功能」。
/// 不读贴图数据本身，只解析目录区（pck 末尾几十 KB），所以几十 MB 的包也很快。
/// </summary>
internal static class PckDirectory
{
    internal struct Summary
    {
        public bool Parsed;
        public int EntryCount;
        public long TotalBytes;
        public long ImageBytes;
        public int ImageCount;
        public int ScriptCount;
    }

    /// <summary>pck 头部 40 字节：magic(4) + 格式版本(4) + 引擎版本(12) + 标志(4) + file_base(8) + 目录偏移(8)。</summary>
    public static Summary Read(string pckPath)
    {
        var s = new Summary();
        try
        {
            using var fs = new FileStream(pckPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            long size = fs.Length;
            var head = new byte[40];
            if (fs.Read(head, 0, head.Length) < head.Length) return s;
            if (head[0] != (byte)'G' || head[1] != (byte)'D' || head[2] != (byte)'P' || head[3] != (byte)'C')
                return s;

            uint ver = BitConverter.ToUInt32(head, 4);
            long dirStart;
            if (ver >= 2)
            {
                long fileBase = BitConverter.ToInt64(head, 24);
                long dirOffset = BitConverter.ToInt64(head, 32);
                // 多数 Mod 的目录区在文件末尾（dirOffset 有效）；没有就退回 fileBase。
                dirStart = dirOffset > 0 && dirOffset < size ? dirOffset : fileBase;
            }
            else dirStart = 84; // Godot 3 的 pck：头部 + 64 字节保留区后就是文件表

            if (dirStart <= 0 || dirStart >= size) return s;
            fs.Seek(dirStart, SeekOrigin.Begin);

            var buf = new byte[4];
            if (fs.Read(buf, 0, 4) < 4) return s;
            uint count = BitConverter.ToUInt32(buf, 0);
            if (count == 0 || count > 300000) return s; // 明显不是文件表：放弃，别乱读

            var pair = new byte[16];
            var md5 = new byte[16];
            for (uint i = 0; i < count; i++)
            {
                if (fs.Read(buf, 0, 4) < 4) break;
                int len = (int)BitConverter.ToUInt32(buf, 0);
                if (len <= 0 || len > 8192) break;
                var nameBytes = new byte[len];
                if (fs.Read(nameBytes, 0, len) < len) break;
                int nul = Array.IndexOf(nameBytes, (byte)0);
                var name = System.Text.Encoding.UTF8.GetString(nameBytes, 0, nul < 0 ? len : nul);
                if (fs.Read(pair, 0, 16) < 16) break;  // 数据偏移 + 长度
                long dataSize = BitConverter.ToInt64(pair, 8);
                if (fs.Read(md5, 0, 16) < 16) break;
                if (ver >= 2 && fs.Read(buf, 0, 4) < 4) break; // 条目标志

                s.EntryCount++;
                s.TotalBytes += dataSize;
                var ext = Path.GetExtension(name).ToLowerInvariant();
                if (ModScanner.IsImageExt(ext)) { s.ImageBytes += dataSize; s.ImageCount++; }
                else if (ext == ".cs") s.ScriptCount++;
            }
            s.Parsed = s.EntryCount > 0;
        }
        catch { /* 不是合法 pck / 被占用：当作解析失败，调用方按旧规则兜底 */ }
        return s;
    }
}

public static class ModToggle
{
    public static (bool Ok, string Message) SetEnabled(ModItem item, bool enable)
    {
        try
        {
            if (item.IsEnabled == enable) return (true, "");
            if (!Directory.Exists(item.SourceDir)) return (false, "目录已不存在，请刷新列表");
            Paths.EnsureDirs();

            var destRoot = enable ? Paths.ModsDir : Paths.DisabledDir;
            var dest = Path.Combine(destRoot, item.DirName);
            if (Directory.Exists(dest))
            {
                dest = PathSafety.UniquePath(dest);
                Log.Write($"目标已存在同名目录，改名为 {Path.GetFileName(dest)}");
            }

            Directory.Move(item.SourceDir, dest);
            Log.Write($"{(enable ? "启用" : "禁用")} Mod: {item.DirName} -> {dest}");
            return (true, $"已{(enable ? "启用" : "禁用")}「{item.NameText}」");
        }
        catch (Exception ex)
        {
            Log.Write($"切换 Mod 状态失败 {item.DirName}: {ex}");
            return (false, "移动失败（文件可能被占用）：" + ex.Message);
        }
    }

    /// <summary>从磁盘彻底删除某个 Mod（无论它当前在 mods 还是 mods_disabled 目录）。</summary>
    public static (bool Ok, string Message) Delete(ModItem item)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(item.SourceDir) || !Directory.Exists(item.SourceDir))
                return (false, "目录已不存在，请刷新列表");
            Directory.Delete(item.SourceDir, true);
            Log.Write($"删除 Mod: {item.DirName} @ {item.SourceDir}");
            return (true, $"已删除「{item.NameText}」");
        }
        catch (Exception ex)
        {
            Log.Write($"删除 Mod 失败 {item.DirName}: {ex}");
            return (false, "删除失败（文件可能被占用）：" + ex.Message);
        }
    }
}

public static class SevenZipService
{
    public static void Extract(string archive, string outDir)
    {
        Directory.CreateDirectory(outDir);
        if (!File.Exists(Paths.SevenZipExe))
            throw new FileNotFoundException("找不到解压组件 launcher_tools\\7z.exe，无法解压 rar / 7z");

        var psi = new ProcessStartInfo
        {
            FileName = Paths.SevenZipExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("x");
        psi.ArgumentList.Add("-o" + outDir);
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-bso0");
        psi.ArgumentList.Add("-bsp0");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(archive);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 7z.exe");
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        if (!proc.WaitForExit(180_000))
        {
            try { proc.Kill(true); } catch { }
            throw new TimeoutException("解压超时（超过 3 分钟）");
        }
        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"7z 解压失败 (退出码 {proc.ExitCode})：{(stderr + stdout).Trim()}");
    }
}

/// <summary>
/// 重复替换时的冲突信息，交给 UI 层弹窗确认用。
/// </summary>
public readonly record struct ModReplaceConflict(
    string NewName, string NewVersion, string ExistingDir, string ExistingVersion);

public static class ImportService
{
    private enum Kind { Folder, Zip, SevenZip, Single, Unsupported }

    /// <summary>
    /// 下载页装完后该不该勾选：更新已存在的 Mod 一律保留原来的勾选状态，
    /// 只有全新安装才用「下载后默认启用」这个设置。
    /// （1.9.9 修：之前无条件套默认值，更新会把已勾选的 Mod 变成未勾选。）
    /// </summary>
    internal static bool ResolveDownloadedEnableState(bool isUpdate, bool wasEnabled, bool defaultEnable)
        => isUpdate ? wasEnabled : defaultEnable;

    /// <summary>
    /// 拖入 / 导入 Mod。会做重复检验：
    /// 相同版本静默替换；更高版本经 confirmReplace 弹窗确认后替换；
    /// 更低版本跳过（保留已安装的新版本）。confirmReplace 为 null 时（如测试环境）
    /// 更高版本默认直接替换。
    /// </summary>
    public static List<ImportResult> Import(
        IEnumerable<string> paths,
        Func<ModReplaceConflict, bool>? confirmReplace = null)
    {
        var results = new List<ImportResult>();
        Paths.EnsureDirs();

        foreach (var raw in paths)
        {
            string? temp = null;
            string? dest = null;
            var label = Path.GetFileName(raw.TrimEnd('\\', '/'));
            try
            {
                var reject = RejectReason(raw);
                if (reject != null)
                {
                    results.Add(new ImportResult(label, false, reject, false));
                    continue;
                }

                var kind = Classify(raw);
                if (kind == Kind.Unsupported)
                {
                    results.Add(new ImportResult(label, false, "不支持的类型（只接受文件夹 / .zip / .rar / .7z / .pck / .dll / .json）", false));
                    continue;
                }

                temp = Path.Combine(Path.GetTempPath(), "sts2launcher_" + Guid.NewGuid().ToString("N"));
                var payload = Path.Combine(temp, "payload");
                Directory.CreateDirectory(payload);

                switch (kind)
                {
                    case Kind.Folder:
                        CopyTree(raw, payload);
                        break;
                    case Kind.Zip:
                        ZipFile.ExtractToDirectory(raw, payload, true);
                        break;
                    case Kind.SevenZip:
                        SevenZipService.Extract(raw, payload);
                        break;
                    case Kind.Single:
                        File.Copy(raw, Path.Combine(payload, Path.GetFileName(raw)), true);
                        break;
                }

                var unsafeEntries = UnsafeEntries(payload);
                if (unsafeEntries.Count > 0)
                {
                    results.Add(new ImportResult(label, false,
                        "已拒绝：包内包含不安全路径（" + string.Join("、", unsafeEntries.Take(3)) + "）", false));
                    continue;
                }
                if (!Directory.EnumerateFileSystemEntries(payload, "*", SearchOption.AllDirectories).Any())
                {
                    results.Add(new ImportResult(label, false, "已拒绝：里面没有文件", false));
                    continue;
                }

                // ===== 重复检验：相同版本静默替换；更高版本弹窗确认后替换；更低版本跳过 =====
                var incoming = ModScanner.Identify(payload, true);
                var suggestion = PathSafety.SanitizeName(SuggestName(raw, kind, incoming.DisplayName));
                var existing = FindExistingMod(incoming, suggestion);
                if (existing != null)
                {
                    int cmp = GamePackageService.CompareVersions(incoming.Version, existing.Version);
                    if (cmp == 0)
                    {
                        ReplaceExisting(existing, payload, results,
                            $"已替换为相同版本 {incoming.Version}");
                        continue;
                    }
                    if (cmp < 0)
                    {
                        results.Add(new ImportResult(label, false,
                            $"已跳过：已安装更高版本 {existing.Version}，未替换", false, Skipped: true));
                        Log.Write($"跳过更低版本 Mod: {label}（已装 {existing.Version}）");
                        continue;
                    }
                    // 更高版本：弹窗确认（confirmReplace 为 null 时默认替换）
                    var conflict = new ModReplaceConflict(
                        NewName: incoming.DisplayName,
                        NewVersion: incoming.Version,
                        ExistingDir: existing.DisplayName,
                        ExistingVersion: existing.Version);
                    bool doReplace = confirmReplace?.Invoke(conflict) ?? true;
                    if (doReplace)
                    {
                        ReplaceExisting(existing, payload, results,
                            $"已升级替换：{existing.Version} → {incoming.Version}", true);
                    }
                    else
                    {
                        results.Add(new ImportResult(label, false,
                            $"已取消替换：保留已安装的 {existing.Version}", false, Skipped: true));
                        Log.Write($"用户取消替换 Mod: {label}（已装 {existing.Version}）");
                    }
                    continue;
                }

                var name = PathSafety.SanitizeName(SuggestName(raw, kind, incoming.DisplayName));
                dest = PathSafety.UniquePath(Path.Combine(Paths.ModsDir, name));
                CopyTree(payload, dest);

                bool has = ModScanner.HasManifest(dest);
                label = Path.GetFileName(dest);
                results.Add(new ImportResult(label, true,
                    has ? "导入成功" : "导入成功，但缺少 <mod_id>.json 清单，游戏不会识别", !has));
                Log.Write($"导入成功: {raw} -> {dest}{(has ? "" : " [缺少清单]")}");
            }
            catch (Exception ex)
            {
                if (dest != null) TryDelete(dest);
                results.Add(new ImportResult(label, false, "导入失败：" + ex.Message, false));
                Log.Write($"导入失败 {raw}: {ex}");
            }
            finally
            {
                if (temp != null) TryDelete(temp);
            }
        }

        return results;
    }

    /// <summary>
    /// 建议的 Mod 目录名。压缩包名经常是下载站给的 GUID/哈希，
    /// 直接拿来当目录名就成了「数字+字母」的乱码目录，这时退回清单里的 name。
    /// </summary>
    private static string SuggestName(string path, Kind kind, string? manifestName)
    {
        if (kind == Kind.Folder) return new DirectoryInfo(path).Name;

        var stem = Path.GetFileNameWithoutExtension(path);
        var fallback = kind == Kind.Single ? stem + "_mod" : stem;
        if (!PathSafety.LooksLikeNoiseName(fallback)) return fallback;

        if (!string.IsNullOrWhiteSpace(manifestName) && !PathSafety.LooksLikeNoiseName(manifestName))
            return manifestName!;
        return fallback;
    }

    private static Kind Classify(string path)
    {
        if (Directory.Exists(path)) return Kind.Folder;
        if (!File.Exists(path)) return Kind.Unsupported;
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".zip" => Kind.Zip,
            ".rar" or ".7z" => Kind.SevenZip,
            ".pck" or ".dll" or ".json" => Kind.Single,
            _ => Kind.Unsupported
        };
    }

    /// <summary>
    /// 在已安装列表里找「同一个 Mod」。优先按清单 id 匹配（最准确）；
    /// 没有 id 时回退为「建议目录名」与已安装目录名（大小写不敏感）匹配。
    /// </summary>
    private static ModItem? FindExistingMod(ModItem incoming, string suggestionName)
    {
        var installed = ModScanner.Scan();
        if (!string.IsNullOrWhiteSpace(incoming.ModId))
        {
            var byId = installed.FirstOrDefault(m =>
                !string.IsNullOrWhiteSpace(m.ModId) &&
                m.ModId.Equals(incoming.ModId, StringComparison.OrdinalIgnoreCase));
            if (byId != null) return byId;
        }
        return installed.FirstOrDefault(m =>
            string.Equals(m.DirName, suggestionName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 用新内容覆盖已存在的 Mod 目录（保留原目录名与原位置，即启用/禁用状态不变）。
    /// </summary>
    private static void ReplaceExisting(ModItem existing, string payload, List<ImportResult> results, string message, bool upgraded = false)
    {
        try
        {
            var target = existing.SourceDir;
            TryDelete(target);
            CopyTree(payload, target);
            bool has = ModScanner.HasManifest(target);
            var finalMsg = has ? message : message + "，但缺少 <mod_id>.json 清单，游戏不会识别";
            results.Add(new ImportResult(Path.GetFileName(target), true, finalMsg, !has));
            Log.Write($"替换 Mod: {target}（{existing.Version} -> 新版本），升级={upgraded}");
        }
        catch (Exception ex)
        {
            results.Add(new ImportResult(Path.GetFileName(existing.SourceDir), false,
                "替换失败：" + ex.Message, false));
            Log.Write($"替换 Mod 失败 {existing.DirName}: {ex}");
        }
    }

    /// <summary>这个路径能不能当作 Mod 导入（文件夹 / 支持的压缩包或单文件）。</summary>
    public static bool IsSupportedSource(string raw)
    {
        if (Directory.Exists(raw)) return true;
        if (!File.Exists(raw)) return false;
        return Path.GetExtension(raw).ToLowerInvariant() switch
        {
            ".zip" or ".rar" or ".7z" or ".pck" or ".dll" or ".json" => true,
            _ => false
        };
    }

    public static string? RejectReason(string raw)
    {
        string full;
        try { full = Path.GetFullPath(raw); }
        catch { return "路径无效"; }

        if (PathSafety.IsUnder(full, Paths.ModsDir))
            return "这是 mods 目录里的 Mod，已经安装过了，无需导入";
        if (PathSafety.IsUnder(full, Paths.DisabledDir))
            return "这是 mods_disabled 里的 Mod，请先在列表里重新勾选";
        if (PathSafety.IsUnder(full, Paths.TempModsDir))
            return "这是临时目录，请先点「修复目录」";
        if (full.TrimEnd('\\', '/').Equals(Paths.Root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase)
            || PathSafety.IsUnder(full, Paths.ToolsDir))
            return "不能导入游戏根目录或启动器组件目录";
        return null;
    }

    private static List<string> UnsafeEntries(string root)
    {
        var bad = new List<string>();
        foreach (var entry in Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, entry);
            if (!PathSafety.IsSafeRelative(root, rel)) bad.Add(rel);
        }
        return bad;
    }

    private static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        var dstRoot = Path.GetFullPath(dst).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;

        foreach (var dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, dir);
            if (!PathSafety.IsSafeRelative(src, rel)) continue;
            var target = Path.GetFullPath(Path.Combine(dst, rel));
            if (!target.StartsWith(dstRoot, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(target);
        }

        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            if (!PathSafety.IsSafeRelative(src, rel)) continue;
            var target = Path.GetFullPath(Path.Combine(dst, rel));
            if (!target.StartsWith(dstRoot, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); }
        catch (Exception ex) { Log.Write($"清理临时目录失败 {path}: {ex.Message}"); }
    }
}

public static class VanillaGuard
{
    private static string ReadState() => File.ReadAllText(Paths.StatePath);

    public static bool Prepare()
    {
        Paths.EnsureDirs();
        if (Directory.Exists(Paths.TempModsDir))
            throw new InvalidOperationException("存在上次未复原的临时目录，请先点「修复目录」");
        if (!Directory.Exists(Paths.ModsDir))
            Directory.CreateDirectory(Paths.ModsDir);

        Directory.Move(Paths.ModsDir, Paths.TempModsDir);
        var st = new LauncherState
        {
            OriginalPath = Paths.ModsDir,
            TempPath = Paths.TempModsDir,
            Timestamp = DateTime.Now.ToString("O"),
            Mode = "vanilla"
        };
        File.WriteAllText(Paths.StatePath, JsonSerializer.Serialize(st), new UTF8Encoding(false));
        Log.Write("原版运行：已临时把 mods 改名为 mods__sts2launcher_tmp");
        return true;
    }

    public static void Restore()
    {
        if (!File.Exists(Paths.StatePath)) return;
        try
        {
            var st = JsonSerializer.Deserialize<LauncherState>(ReadState()) ?? new LauncherState();
            if (Directory.Exists(st.OriginalPath)
                && !Directory.EnumerateFileSystemEntries(st.OriginalPath).Any())
            {
                // 若期间被别的代码误建了一个空的 mods，删掉它以便正常复原
                try { Directory.Delete(st.OriginalPath); } catch { }
            }
            if (Directory.Exists(st.TempPath) && !Directory.Exists(st.OriginalPath))
            {
                Directory.Move(st.TempPath, st.OriginalPath);
                Log.Write("原版运行结束：mods 目录已复原");
            }
            File.Delete(Paths.StatePath);
        }
        catch (Exception ex) { Log.Write("复原 mods 目录失败: " + ex); }
    }

    public static string SelfHeal()
    {
        if (!File.Exists(Paths.StatePath)) return "";
        try
        {
            var st = JsonSerializer.Deserialize<LauncherState>(ReadState()) ?? new LauncherState();
            bool temp = Directory.Exists(st.TempPath);
            bool orig = Directory.Exists(st.OriginalPath);
            if (temp && !orig)
            {
                Directory.Move(st.TempPath, st.OriginalPath);
                File.Delete(Paths.StatePath);
                Log.Write("SelfHeal：已自动复原上次异常退出留下的 mods 目录");
                return "已自动复原上次异常退出留下的 mods 目录。";
            }
            if (temp && orig)
                return "检测到 mods 与临时目录同时存在，请点右下角「修复目录」处理。";
            File.Delete(Paths.StatePath);
            return "";
        }
        catch (Exception ex)
        {
            Log.Write("SelfHeal 失败: " + ex);
            return "自动复原失败，请点「修复目录」，详情见 launcher.log。";
        }
    }

    public static string Repair()
    {
        try
        {
            Paths.EnsureDirs();
            Directory.CreateDirectory(Paths.ModsDir);
            if (!Directory.Exists(Paths.TempModsDir))
            {
                if (File.Exists(Paths.StatePath)) File.Delete(Paths.StatePath);
                return "目录状态正常，无需修复。";
            }

            foreach (var sub in Directory.EnumerateDirectories(Paths.TempModsDir))
            {
                var dest = PathSafety.UniquePath(Path.Combine(Paths.ModsDir, Path.GetFileName(sub)));
                Directory.Move(sub, dest);
            }
            foreach (var file in Directory.EnumerateFiles(Paths.TempModsDir))
            {
                var dest = PathSafety.UniquePath(Path.Combine(Paths.ModsDir, Path.GetFileName(file)));
                File.Move(file, dest);
            }
            Directory.Delete(Paths.TempModsDir, true);
            if (File.Exists(Paths.StatePath)) File.Delete(Paths.StatePath);
            Log.Write("Repair：临时目录内容已合并回 mods");
            return "已修复：临时目录内容已合并回 mods。";
        }
        catch (Exception ex)
        {
            Log.Write("Repair 失败: " + ex);
            return "修复失败，详情见 launcher.log：" + ex.Message;
        }
    }
}

public sealed class GameLauncher
{
    private readonly Action<GameCrashContext> _onExited;
    private Process? _proc;
    private IntPtr _memJob = IntPtr.Zero;

    public GameLauncher(Action<GameCrashContext> onExited) => _onExited = onExited;

    /// <summary>Sentry 崩溃记录根目录：%AppData%/SlayTheSpire2/sentry。</summary>
    internal static string SentryDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SlayTheSpire2", "sentry");

    /// <summary>启动前已存在的 sentry run 目录名集合，用于退出时识别本次新增的崩溃记录。</summary>
    private static HashSet<string> SnapshotSentryRuns()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(SentryDir))
                foreach (var d in Directory.EnumerateDirectories(SentryDir))
                    set.Add(Path.GetFileName(d));
        }
        catch { }
        return set;
    }

    /// <summary>
    /// 构造「游戏启动时调用命令」的启动信息：经 cmd /c 执行，无窗口，工作目录为游戏根目录。
    /// 命令为空或纯空白时返回 null（表示不调用任何命令）。
    /// </summary>
    public static ProcessStartInfo? BuildLaunchCommandStartInfo(string command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        return new ProcessStartInfo("cmd.exe", "/c " + command.Trim())
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Paths.Root
        };
    }

    public bool IsRunning => _proc is { HasExited: false };

    public (bool Ok, string Message) Launch(bool modded, LauncherConfig cfg)
    {
        if (!File.Exists(Paths.GameExe))
            return (false, "找不到 SlayTheSpire2.exe，请把启动器放在游戏根目录。");

        // 记录本次启动基线：用于退出时判断是否有「新的」fatal 崩溃记录。
        var sentryBefore = SnapshotSentryRuns();
        var startedUtc = DateTime.UtcNow;

        var psi = new ProcessStartInfo
        {
            FileName = Paths.GameExe,
            WorkingDirectory = Paths.Root,
            UseShellExecute = false
        };

        bool useArg = false, useRename = false;
        if (!modded)
        {
            useArg = cfg.NomodsArgVerified && cfg.UseNoModsArg;
            useRename = !useArg && cfg.StrictVanillaFallback;
            if (useRename)
            {
                try { VanillaGuard.Prepare(); }
                catch (Exception ex)
                {
                    return (false, "无法临时移开 mods 目录，请点「修复目录」后重试：" + ex.Message);
                }
            }
        }

        // 参数统一由 LaunchArguments 构造：渲染驱动 + nomods + 用户透传参数。
        foreach (var arg in LaunchArguments.Build(cfg, modded, useArg))
            psi.ArgumentList.Add(arg);

        try
        {
            _proc = Process.Start(psi);
            if (_proc == null) throw new InvalidOperationException("进程启动返回空");

            // 手动内存上限：对游戏进程施加 Job Object 虚拟内存上限。失败只记录，不影响启动。
            if (MemoryLimitJob.IsEnabled(cfg.MemoryMode, cfg.MemoryLimitMb) && _proc != null)
            {
                var applied = MemoryLimitJob.Apply(_proc, cfg.MemoryLimitMb);
                if (applied.Ok)
                {
                    _memJob = applied.Handle;
                    Log.Write(applied.Message);
                }
                else
                {
                    Log.Write("内存上限未生效（不影响启动）：" + applied.Message);
                }
            }
        }
        catch (Exception ex)
        {
            if (useRename) VanillaGuard.Restore();
            Log.Write("启动游戏失败: " + ex);
            return (false, "启动失败：" + ex.Message);
        }

        var args = string.Join(" ", psi.ArgumentList.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a));
        Log.Write($"启动游戏 {(modded ? "[加 Mod]" : "[原版]")}: {Path.GetFileName(psi.FileName)} {args}"
                  + (useRename ? " （mods 已临时移开）" : "")
                  + (useArg ? " （裸 nomods 参数）" : ""));

        cfg.LastMode = modded ? "modded" : "vanilla";
        ConfigService.Save(cfg);

        // 游戏启动时调用命令：在游戏进程起来后并发触发（失败只记录，不影响游戏）。
        var cmdPsi = BuildLaunchCommandStartInfo(cfg.LaunchCommand);
        if (cmdPsi != null)
        {
            try
            {
                Process.Start(cmdPsi);
                Log.Write("启动期调用命令已触发：" + cfg.LaunchCommand);
            }
            catch (Exception ex)
            {
                Log.Write("启动期调用命令失败（不影响游戏）：" + ex.Message);
            }
        }

        var proc = _proc ?? throw new InvalidOperationException("进程句柄为空");
        proc.EnableRaisingEvents = true;
        proc.Exited += (_, _) =>
        {
            if (_memJob != IntPtr.Zero) { MemoryLimitJob.Close(_memJob); _memJob = IntPtr.Zero; }
            if (useRename) VanillaGuard.Restore();

            int? exitCode = null;
            try { exitCode = proc.ExitCode; } catch { }
            Log.Write($"游戏进程已退出（退出码 {(exitCode?.ToString() ?? "未知")}）");

            var ctx = BuildCrashContext(exitCode, modded, sentryBefore, startedUtc);
            if (ctx.Crashed)
                Log.Write($"检测到本次为异常退出：exitCode={exitCode?.ToString() ?? "未知"}, "
                          + $"新增 sentry 崩溃记录 {ctx.NewSentryRuns.Count} 个");
            try { _onExited(ctx); } catch (Exception ex) { Log.Write("退出回调异常: " + ex.Message); }
        };

        return (true, useRename
            ? "已启动原版（mods 目录暂时移开，游戏退出后自动复原）"
            : useArg ? "已启动原版（nomods 参数）" : "游戏已启动");
    }

    /// <summary>
    /// 崩溃证据关键字：breadcrumb 里出现这些才是「真崩溃」。
    /// 不含 "fatal" —— Sentry 每次会话的 event 都写 level=fatal，正常退出也有，不能作为判据。
    /// </summary>
    internal static readonly string[] CrashEvidenceMarkers =
    {
        "Exception", "TypeLoadException", "AmbiguousMatchException", "NullReferenceException",
        "Could not load type", "Unhandled", "at MegaCrit.", "--->", "System."
    };

    /// <summary>
    /// 退出时构造崩溃上下文。
    ///
    /// 判定规则（1.9.1 修正）：**只有退出码非 0 才判崩溃**；退出码拿不到时才退回看
    /// sentry breadcrumb 的真实异常文本。
    ///
    /// 为什么不再用 breadcrumb 单独判崩溃：这游戏的 Sentry 会把 Mod 抛出的、游戏自己
    /// 捕获并继续运行的异常也写成 category=Exception / level=fatal 的 breadcrumb
    /// （实测：JmcModLib 退出时访问已释放控件、Method not found 等），而进程仍以
    /// 退出码 0 正常结束。旧规则看到 breadcrumb 里有 "Exception" 就判崩溃，导致每次
    /// 正常关游戏都弹「崩溃分析」。level=fatal 同样不能作为判据——Sentry 每次会话都写。
    /// 只读检查，不改任何文件。
    /// </summary>
    internal static GameCrashContext BuildCrashContext(
        int? exitCode, bool modded, HashSet<string> sentryBefore, DateTime startedUtc, string? sentryDir = null)
    {
        var ctx = new GameCrashContext
        {
            ExitCode = exitCode,
            Modded = modded,
            StartedUtc = startedUtc,
            GodotLogPath = ModLoadLog.LogPath
        };

        var scanDir = sentryDir ?? SentryDir;
        bool newFatal = false;
        try
        {
            if (Directory.Exists(scanDir))
            {
                foreach (var d in Directory.EnumerateDirectories(scanDir))
                {
                    var name = Path.GetFileName(d);
                    bool isNew = !sentryBefore.Contains(name);
                    // 即使目录名已存在，只要本次运行期间有 fatal 文件被更新也算
                    // 关键：Sentry 每次运行都会写一个 __sentry-event，里面固定含 level=fatal
                    // （这是它的会话事件格式，正常退出也有），绝不能据此判定崩溃。
                    // 真正的崩溃必须有「实际异常文本」：breadcrumb 里的 Exception / TypeLoad 等。
                    bool hasCrashEvidence = false;
                    try
                    {
                        var bc = Path.Combine(d, "__sentry-breadcrumb1");
                        if (File.Exists(bc))
                        {
                            var lastWrite = File.GetLastWriteTimeUtc(bc);
                            if (lastWrite >= startedUtc.AddSeconds(-2))
                            {
                                var content = ReadAllTextSafe(bc);
                                // breadcrumb 必须出现真实异常标志，而不是仅有 fatal 会话元数据
                                foreach (var marker in CrashEvidenceMarkers)
                                {
                                    if (content.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                                    {
                                        hasCrashEvidence = true;
                                        break;
                                    }
                                }
                            }
                        }
                    }
                    catch { }

                    if (hasCrashEvidence && (isNew || Directory.GetLastWriteTimeUtc(d) >= startedUtc.AddSeconds(-2)))
                    {
                        AddUniquePath(ctx.NewSentryRuns, d);
                        newFatal = true;
                    }
                }
            }
        }
        catch { }

        // 退出码是唯一可靠的「真的崩了」信号：Windows 上进程因未处理异常终止时
        // 退出码一定非 0。退出码 0 时 breadcrumb 里的异常只是 Mod 记录的非致命错误，
        // 记进日志备查即可，不弹崩溃分析。
        if (exitCode is 0)
        {
            if (newFatal)
                Log.Write($"本次运行有 {ctx.NewSentryRuns.Count} 条异常 breadcrumb，但退出码为 0，判为正常退出");
            ctx.Crashed = false;
        }
        else
        {
            // 退出码非 0 → 崩溃；退出码未知 → 退回 breadcrumb 证据
            ctx.Crashed = exitCode.HasValue ? exitCode.Value != 0 : newFatal;
        }
        return ctx;
    }

    private static string ReadAllTextSafe(string path)
    {
        try { return File.ReadAllText(path, Encoding.UTF8); }
        catch { return ""; }
    }

    private static void AddUniquePath(List<string> list, string path)
    {
        if (!list.Any(x => string.Equals(x, path, StringComparison.OrdinalIgnoreCase)))
            list.Add(path);
    }
}
