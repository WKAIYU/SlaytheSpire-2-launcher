using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>存档工具的结果。</summary>
public sealed class SaveToolResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public List<string> Notes { get; set; } = new();
}

/// <summary>
/// 存档工具：一键解锁图鉴进度、导出 / 导入存档。
/// 存档位置： %APPDATA%\SlayTheSpire2\steam\<steamid>\
///   ├ profile.save / settings.save
///   └ profile<N>\saves\  prefs.save / progress.save（图鉴、解锁、统计）
/// 原则：改任何存档前先备份；游戏运行时拒绝操作。
/// </summary>
public static class SaveService
{
    public static string SaveRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SlayTheSpire2", "steam");

    /// <summary>导出 / 备份存放目录（项目根下的资料目录，避免被当成游戏文件）。</summary>
    public static string BackupRoot => GamePackageService.ResolveDataDir("sts2_launcher_saves");

    public static bool GameRunning => Process.GetProcessesByName("SlayTheSpire2").Length > 0;

    /// <summary>找到所有含 profile.save 的存档目录（每个 SteamID 一个）。</summary>
    public static List<string> FindSaveDirs()
    {
        var list = new List<string>();
        try
        {
            if (!Directory.Exists(SaveRoot)) return list;
            foreach (var dir in Directory.EnumerateDirectories(SaveRoot))
                if (File.Exists(Path.Combine(dir, "profile.save"))) list.Add(dir);
        }
        catch (Exception ex) { Log.Write("枚举存档目录失败: " + ex.Message); }
        return list;
    }

    // ============ 一键解锁图鉴进度 ============

    /// <summary>从 sts2.xml 提取的模型 ID 按类别分组。</summary>
    private static readonly Lazy<Dictionary<string, List<string>>> ModelIds = new(ExtractModelIds);

    /// <summary>
    /// 游戏的 ModelId 规则：类名 PascalCase → 大写下划线，如 StrikeIronclad → CARD.STRIKE_IRONCLAD。
    /// 类名取自编译器生成的 sts2.xml 文档（权威且随游戏版本更新）。
    /// </summary>
    private static Dictionary<string, List<string>> ExtractModelIds()
    {
        var map = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        try
        {
            var xml = Path.Combine(Paths.Root, "data_sts2_windows_x86_64", "sts2.xml");
            if (!File.Exists(xml)) return map;

            var nsToCat = new (string Ns, string Cat)[]
            {
                ("MegaCrit.Sts2.Core.Models.Cards.",        "CARD."),
                ("MegaCrit.Sts2.Core.Models.Relics.",       "RELIC."),
                ("MegaCrit.Sts2.Core.Models.Potions.",      "POTION."),
                ("MegaCrit.Sts2.Core.Models.Events.",       "EVENT."),
                ("MegaCrit.Sts2.Core.Models.Characters.",   "CHARACTER."),
                ("MegaCrit.Sts2.Core.Models.Achievements.", "ACHIEVEMENT."),
            };

            foreach (var m in Regex.Matches(File.ReadAllText(xml), @"T:([A-Za-z0-9_.]+)").Cast<Match>())
            {
                var full = m.Groups[1].Value;
                foreach (var (ns, cat) in nsToCat)
                {
                    // 允许任意深度的子命名空间（如 Models.Cards.Red.PommelStrike）
                    if (!full.StartsWith(ns, StringComparison.Ordinal)) continue;
                    var cls = full[ns.Length..];
                    if (cls.Contains('+') || cls.Contains('<')) continue; // 跳过嵌套类/泛型
                    var id = cat + ToSnake(cls);
                    if (!map.TryGetValue(cat, out var list))
                        map[cat] = list = new List<string>();
                    if (!list.Contains(id)) list.Add(id);
                }
            }
        }
        catch (Exception ex) { Log.Write("提取模型 ID 失败: " + ex.Message); }
        return map;
    }

    private static string ToSnake(string name)
    {
        var sb = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (i > 0)
            {
                bool prevUpper = char.IsUpper(name[i - 1]);
                bool prevLower = char.IsLower(name[i - 1]);
                bool prevDigit = char.IsDigit(name[i - 1]);
                bool boundary =
                    (prevLower && char.IsUpper(c)) ||
                    (prevDigit && char.IsLetter(c)) ||
                    (prevUpper && char.IsUpper(c) && i + 1 < name.Length && char.IsLower(name[i + 1]));
                if (boundary) sb.Append('_');
            }
            sb.Append(char.ToUpperInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>
    /// 游戏内全部已知的 Epoch ID。
    /// 直接取自 sts2.dll 的用户字符串表，与 <c>MegaCrit.Sts2.Core.Timeline.Epochs.*</c> 中的
    /// 每个 Epoch 类一一对应（每个类的 get_Id 返回的就是这些字符串）。
    /// 游戏在 <c>ProgressState.ParseEpochs</c> 里会校验 ID，非法 ID 会被直接跳过。
    /// </summary>
    private static readonly string[] KnownEpochIds =
    {
        "ACT2_B_EPOCH", "ACT3_B_EPOCH",
        "COLORLESS1_EPOCH", "COLORLESS2_EPOCH", "COLORLESS3_EPOCH", "COLORLESS4_EPOCH",
        "COLORLESS5_EPOCH",
        "CUSTOM_AND_SEEDS_EPOCH", "DAILY_RUN_EPOCH", "DARV_EPOCH",
        "DEFECT1_EPOCH", "DEFECT2_EPOCH", "DEFECT3_EPOCH", "DEFECT4_EPOCH", "DEFECT5_EPOCH",
        "DEFECT6_EPOCH", "DEFECT7_EPOCH",
        "EVENT1_EPOCH", "EVENT2_EPOCH", "EVENT3_EPOCH",
        "IRONCLAD2_EPOCH", "IRONCLAD3_EPOCH", "IRONCLAD4_EPOCH", "IRONCLAD5_EPOCH",
        "IRONCLAD6_EPOCH", "IRONCLAD7_EPOCH",
        "NECROBINDER1_EPOCH", "NECROBINDER2_EPOCH", "NECROBINDER3_EPOCH", "NECROBINDER4_EPOCH",
        "NECROBINDER5_EPOCH", "NECROBINDER6_EPOCH", "NECROBINDER7_EPOCH",
        "NEOW_EPOCH", "OROBAS_EPOCH",
        "POTION1_EPOCH", "POTION2_EPOCH",
        "REGENT1_EPOCH", "REGENT2_EPOCH", "REGENT3_EPOCH", "REGENT4_EPOCH", "REGENT5_EPOCH",
        "REGENT6_EPOCH", "REGENT7_EPOCH",
        "RELIC1_EPOCH", "RELIC2_EPOCH", "RELIC3_EPOCH", "RELIC4_EPOCH", "RELIC5_EPOCH",
        "SILENT1_EPOCH", "SILENT2_EPOCH", "SILENT3_EPOCH", "SILENT4_EPOCH", "SILENT5_EPOCH",
        "SILENT6_EPOCH", "SILENT7_EPOCH",
        "UNDERDOCKS_EPOCH",
    };

    /// <summary>
    /// 把所有 Epoch 标记为「已获得」，这是游戏真正的解锁总开关。
    /// 游戏侧逻辑（逆向自 sts2.dll）：
    ///   1. <c>ProgressState.ParseEpochs</c> 读取 progress.save 的 epochs 数组，
    ///      只接受 state 属于 [NoSlot, Obtained, Revealed] 的条目，ID 非法的条目会被跳过；
    ///   2. <c>UnlockState..ctor</c> 用 <c>state == EpochState.Obtained</c> 的条目 ID 组成
    ///      <c>_unlockedEpochIds</c>；
    ///   3. <c>UnlockState.get_Characters</c> 会把「解锁 Epoch 尚未获得」的角色从可选列表里剔除，
    ///      <c>IsEpochRevealed(epochId)</c> 也查同一个集合 —— 所以卡牌 / 遗物 / 药水 / 事件图鉴同样由它决定。
    /// 因此把 epochs 全部置为 obtained，即可一次性解锁全部角色与图鉴。
    /// </summary>
    /// <returns>新增的 Epoch 条目数。</returns>
    private static int UnlockEpochs(Dictionary<string, JsonElement> root)
    {
        var list = new List<JsonElement>();
        var existing = new HashSet<string>(StringComparer.Ordinal);

        if (root.TryGetValue("epochs", out var v) && v.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in v.EnumerateArray())
            {
                list.Add(item.Clone());
                if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                    && idEl.GetString() is { } id)
                    existing.Add(id);
            }
        }

        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int added = 0;
        foreach (var id in KnownEpochIds)
        {
            if (existing.Contains(id)) continue;
            list.Add(JsonSerializer.SerializeToElement(new Dictionary<string, object?>
            {
                ["id"] = id,
                // EpochState.Obtained 的枚举名，游戏按 snake_case 序列化枚举
                ["state"] = "obtained",
                ["obtain_date"] = now,
            }));
            existing.Add(id);
            added++;
        }

        root["epochs"] = JsonSerializer.SerializeToElement(list);
        return added;
    }

    /// <summary>
    /// 所有可玩角色 ID（CHARACTER.XXX），从游戏数据推导，失败时回落到已知角色。
    /// 注意：character_stats 只是「每个角色的统计」，不是解锁开关（游戏会按真实解锁状态重建它），
    /// 真正的开关是 epochs 数组 —— 见 <see cref="UnlockEpochs"/>。
    /// </summary>
    private static readonly Lazy<List<string>> CharacterIds = new(ExtractCharacterIds);

    /// <summary>
    /// 推导角色 ID：
    ///   1) 核心角色类 MegaCrit.Sts2.Core.Models.Characters.&lt;Name&gt;（Ironclad/Silent/Defect/Deprived …）
    ///   2) 内容角色（Necrobinder/Regent 等未在 Characters 命名空间文档化的）通过起始牌
    ///      Strike&lt;Name&gt; 反推角色名。
    /// 仅用于补全 character_stats（统计用），解锁角色靠的是 epochs。
    /// </summary>
    private static List<string> ExtractCharacterIds()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var xml = Path.Combine(Paths.Root, "data_sts2_windows_x86_64", "sts2.xml");
            if (File.Exists(xml))
            {
                var text = File.ReadAllText(xml);
                foreach (var m in Regex.Matches(
                             text, @"T:MegaCrit\.Sts2\.Core\.Models\.Characters\.([A-Za-z0-9_]+)").Cast<Match>())
                {
                    var name = m.Groups[1].Value;
                    if (name is "RandomCharacter" or "DeprecatedCharacter") continue;
                    ids.Add("CHARACTER." + ToSnake(name));
                }
                foreach (var m in Regex.Matches(
                             text, @"T:MegaCrit\.Sts2\.Core\.Models\.Cards\.Strike([A-Za-z0-9_]+)").Cast<Match>())
                {
                    var name = m.Groups[1].Value; // Ironclad / Silent / Defect / Necrobinder / Regent …
                    ids.Add("CHARACTER." + ToSnake(name));
                }
            }
        }
        catch (Exception ex) { Log.Write("提取角色 ID 失败: " + ex.Message); }

        // 兜底：解析无果（文件缺失 / 格式变化）时至少覆盖当前已知角色。
        if (ids.Count == 0)
            foreach (var s in new[] { "IRONCLAD", "SILENT", "DEFECT", "DEPRIVED", "NECROBINDER", "REGENT" })
                ids.Add("CHARACTER." + s);

        return ids.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>解锁所有 profile 的全部角色 + 图鉴进度（通过把全部 Epoch 标记为「已获得」）。</summary>
    public static SaveToolResult UnlockProgress()
    {
        var r = new SaveToolResult();
        if (GameRunning) return Fail(r, "游戏正在运行，请先退出游戏再操作存档。");

        var ids = ModelIds.Value;
        // 图鉴 ID 提取失败不影响角色解锁（Epoch 才是总开关），所以只警告不中止。
        if (ids.Count == 0)
            Log.Write("无法从 sts2.xml 提取卡牌 / 遗物 ID，本次只解锁 Epoch（角色与图鉴开关）。");

        var charIds = CharacterIds.Value;

        try
        {
            int profiles = 0;
            foreach (var saveDir in FindSaveDirs())
            {
                foreach (var progress in Directory.EnumerateFiles(
                             saveDir, "progress.save", SearchOption.AllDirectories))
                {
                    profiles++;
                    var json = File.ReadAllText(progress);
                    using var doc = JsonDocument.Parse(json);
                    var root = new Dictionary<string, JsonElement>();
                    foreach (var p in doc.RootElement.EnumerateObject())
                        root[p.Name] = p.Value.Clone();

                    var beforeCodex = CountList(root, "discovered_cards") +
                                 CountList(root, "discovered_relics") +
                                 CountList(root, "discovered_potions") +
                                 CountList(root, "discovered_events") +
                                 CountList(root, "unlocked_achievements");
                    var beforeChars = CountCharacters(root);
                    var beforeEpochs = CountList(root, "epochs");

                    MergeList(root, "discovered_cards", ids, "CARD.");
                    MergeList(root, "discovered_relics", ids, "RELIC.");
                    MergeList(root, "discovered_potions", ids, "POTION.");
                    MergeList(root, "discovered_events", ids, "EVENT.");
                    MergeList(root, "unlocked_achievements", ids, "ACHIEVEMENT.");
                    EnsureCharacters(root, charIds);

                    // 真正的解锁开关：把全部 Epoch 置为「已获得」
                    var addedEpochs = UnlockEpochs(root);

                    var afterCodex = CountList(root, "discovered_cards") +
                                CountList(root, "discovered_relics") +
                                CountList(root, "discovered_potions") +
                                CountList(root, "discovered_events") +
                                CountList(root, "unlocked_achievements");
                    var afterChars = CountCharacters(root);
                    var afterEpochs = CountList(root, "epochs");

                    // 「总解锁数」与实际解锁内容保持一致
                    var totalUnlocks = afterEpochs +
                        CountList(root, "discovered_cards") + CountList(root, "discovered_relics") +
                        CountList(root, "discovered_potions") + CountList(root, "discovered_events");
                    root["total_unlocks"] = JsonSerializer.SerializeToElement(totalUnlocks);

                    // 写前备份
                    var bakDir = Path.Combine(BackupRoot,
                        "progress_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                    Directory.CreateDirectory(bakDir);
                    File.Copy(progress, Path.Combine(bakDir, "progress.save"), true);
                    File.WriteAllText(Path.Combine(bakDir, "原始路径.txt"), progress, new UTF8Encoding(false));

                    var opts = new JsonSerializerOptions { WriteIndented = true };
                    File.WriteAllText(progress, JsonSerializer.Serialize(root, opts), new UTF8Encoding(false));

                    r.Notes.Add($"{Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(progress)))}" +
                                $"：Epoch {beforeEpochs} → {afterEpochs}（新增 {addedEpochs}），" +
                                $"图鉴条目 {beforeCodex} → {afterCodex}，角色统计 {beforeChars} → {afterChars}" +
                                $"，原文件备份在 {bakDir}");
                }
            }

            if (profiles == 0) return Fail(r, "没有找到任何存档（progress.save）。");
            r.Ok = true;
            r.Message = $"已解锁 {profiles} 个存档：全部 {KnownEpochIds.Length} 个 Epoch 标记为「已获得」" +
                        $"（角色与图鉴的总开关），并补全图鉴条目。" +
                        $"原文件已备份，可在存档目录里手动还原。";
            Log.Write("解锁进度: " + r.Message + " | " + string.Join(" | ", r.Notes));
            return r;
        }
        catch (Exception ex)
        {
            Log.Write("解锁进度失败: " + ex);
            return Fail(r, "解锁失败：" + ex.Message);
        }
    }

    private static int CountCharacters(Dictionary<string, JsonElement> root)
        => root.TryGetValue("character_stats", out var v) && v.ValueKind == JsonValueKind.Array
            ? v.GetArrayLength() : 0;

    /// <summary>
    /// 确保 character_stats 里包含全部角色（角色是否可选由这个数组决定）。
    /// 已有条目原样保留，缺失的补一条与 Ironclad 同构的零值记录。
    /// </summary>
    private static void EnsureCharacters(Dictionary<string, JsonElement> root, List<string> charIds)
    {
        var existing = new List<JsonElement>();
        var existingIds = new HashSet<string>(StringComparer.Ordinal);
        if (root.TryGetValue("character_stats", out var v) && v.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in v.EnumerateArray())
            {
                existing.Add(item.Clone());
                if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                    existingIds.Add(idEl.GetString()!);
            }
        }

        bool changed = false;
        foreach (var id in charIds)
        {
            if (existingIds.Contains(id)) continue;
            var obj = new Dictionary<string, object?>
            {
                ["badges"] = new List<string>(),
                ["best_win_streak"] = 0,
                ["current_streak"] = 0,
                ["fastest_win_time"] = -1,
                ["id"] = id,
                ["max_ascension"] = 0,
                ["playtime"] = 0,
                ["preferred_ascension"] = 0,
                ["total_losses"] = 0,
                ["total_wins"] = 0,
            };
            existing.Add(JsonSerializer.SerializeToElement(obj));
            existingIds.Add(id);
            changed = true;
        }

        if (changed)
            root["character_stats"] = JsonSerializer.SerializeToElement(existing);
    }

    private static int CountList(Dictionary<string, JsonElement> root, string key)
        => root.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Array ? v.GetArrayLength() : 0;

    private static void MergeList(Dictionary<string, JsonElement> root, string key,
        Dictionary<string, List<string>> ids, string prefix)
    {
        var existing = new List<string>();
        if (root.TryGetValue(key, out var v) && v.ValueKind == JsonValueKind.Array)
            foreach (var item in v.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } s)
                    existing.Add(s);
        if (ids.TryGetValue(prefix, out var all))
            foreach (var id in all)
                if (!existing.Contains(id)) existing.Add(id);
        root[key] = JsonSerializer.SerializeToElement(existing);
    }

    // ============ 导出 / 导入 ============

    /// <summary>把全部存档打包导出。</summary>
    public static SaveToolResult Export()
    {
        var r = new SaveToolResult();
        if (GameRunning) return Fail(r, "游戏正在运行，请先退出游戏再导出存档。");
        var dirs = FindSaveDirs();
        if (dirs.Count == 0) return Fail(r, "没有找到存档目录。");

        try
        {
            Directory.CreateDirectory(BackupRoot);
            var zip = Path.Combine(BackupRoot,
                "存档导出_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip");
            using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            {
                foreach (var dir in dirs)
                {
                    var baseName = Path.GetFileName(dir);
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(dir, f);
                        archive.CreateEntryFromFile(f, baseName + "/" + rel, CompressionLevel.Optimal);
                    }
                }
            }
            r.Ok = true;
            r.Message = "导出完成：" + zip;
            Log.Write(r.Message);
            return r;
        }
        catch (Exception ex)
        {
            Log.Write("导出存档失败: " + ex);
            return Fail(r, "导出失败：" + ex.Message);
        }
    }

    /// <summary>从导出包导入存档（先备份当前存档）。</summary>
    public static SaveToolResult Import(string zipPath)
    {
        var r = new SaveToolResult();
        if (GameRunning) return Fail(r, "游戏正在运行，请先退出游戏再导入存档。");
        if (!File.Exists(zipPath)) return Fail(r, "找不到文件：" + zipPath);

        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            // 找到包内含 profile.save 的层级作为根
            var prefix = FindCommonRoot(zip.Entries.Select(e => e.FullName));
            if (prefix is null)
                return Fail(r, "这个压缩包不像存档导出包（缺少 profile.save）。");

            // 导入前备份当前
            var dirs = FindSaveDirs();
            if (dirs.Count > 0)
            {
                var preDir = Path.Combine(BackupRoot,
                    "导入前备份_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                Directory.CreateDirectory(preDir);
                foreach (var dir in dirs)
                {
                    var baseName = Path.GetFileName(dir);
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(dir, f);
                        var dest = Path.Combine(preDir, baseName, rel);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                        File.Copy(f, dest, true);
                    }
                }
                r.Notes.Add("当前存档已备份到 " + preDir);
            }

            int count = 0;
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var rel = entry.FullName;
                if (prefix.Length > 0 && rel.StartsWith(prefix, StringComparison.Ordinal))
                    rel = rel[prefix.Length..];
                // rel 形如 7656119xxxxx/profile1/saves/progress.save
                var first = rel.Split('/')[0];
                var targetDir = Path.Combine(SaveRoot, first);
                var dest2 = Path.Combine(targetDir, rel[(first.Length + 1)..].Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(dest2)!);
                entry.ExtractToFile(dest2, true);
                count++;
            }

            r.Ok = true;
            r.Message = $"导入完成，共 {count} 个文件。" +
                        (r.Notes.Count > 0 ? " " + string.Join(" ", r.Notes) : "");
            Log.Write(r.Message);
            return r;
        }
        catch (Exception ex)
        {
            Log.Write("导入存档失败: " + ex);
            return Fail(r, "导入失败：" + ex.Message);
        }
    }

    /// <summary>找出 zip 内 profile.save 所在的公共前缀（可能是 7656119…/ 或空）。</summary>
    private static string? FindCommonRoot(IEnumerable<string> names)
    {
        foreach (var n in names)
        {
            if (!n.EndsWith("profile.save", StringComparison.OrdinalIgnoreCase)) continue;
            var idx = n.LastIndexOf("profile.save", StringComparison.Ordinal);
            return n[..idx];
        }
        return null;
    }

    private static SaveToolResult Fail(SaveToolResult r, string msg)
    {
        r.Ok = false; r.Message = msg; Log.Write(msg); return r;
    }
}
