using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

public enum CatalogDiffKind
{
    Same,
    VersionChanged,
    OnlyInstalled,
    OnlyReference
}

/// <summary>本地参考清单里的一条 Mod。</summary>
public sealed record CatalogEntry(string Id, string Name, string Version);

public sealed record CatalogDiff(
    string ModId, string Name, string InstalledVersion, string ReferenceVersion, CatalogDiffKind Kind)
{
    public string Line => Kind switch
    {
        CatalogDiffKind.VersionChanged =>
            $"[版本不同] {Name}   已装 {InstalledVersion}  →  参考 {ReferenceVersion}",
        CatalogDiffKind.OnlyInstalled => $"[仅已装]   {Name}   {InstalledVersion}",
        CatalogDiffKind.OnlyReference => $"[仅参考]   {Name}   {ReferenceVersion}",
        _ => $"[相同]     {Name}   {InstalledVersion}"
    };
}

/// <summary>
/// 本地 Mod 清单比对：把当前已装 Mod 与用户指定的本地目录 / 本地清单 JSON 逐项比对。
///
/// 三条硬约束：只提示、不自动覆盖、不联网；Compare / Render 是纯函数，读来源也只读，
/// 整个比对流程不写任何文件（不写 settings.save、不写游戏文件、不写存档）。
/// </summary>
public static class LocalModCatalog
{
    public static List<CatalogDiff> Compare(IEnumerable<ModItem> installed, IEnumerable<CatalogEntry> reference)
    {
        var a = new Dictionary<string, ModItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in installed) a.TryAdd(Key(m), m);

        var b = new Dictionary<string, CatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in reference)
            b.TryAdd(string.IsNullOrWhiteSpace(e.Id) ? e.Name : e.Id, e);

        var result = new List<CatalogDiff>();
        foreach (var (id, m) in a)
        {
            var name = string.IsNullOrWhiteSpace(m.DisplayName) ? m.DirName : m.DisplayName;
            if (!b.TryGetValue(id, out var e))
            {
                result.Add(new CatalogDiff(id, name, m.Version, "", CatalogDiffKind.OnlyInstalled));
                continue;
            }
            // 任一方没写版本号时不做「版本不同」的误判。
            bool comparable = !string.IsNullOrWhiteSpace(m.Version) && !string.IsNullOrWhiteSpace(e.Version);
            var kind = comparable && !string.Equals(m.Version.Trim(), e.Version.Trim(),
                           StringComparison.OrdinalIgnoreCase)
                ? CatalogDiffKind.VersionChanged
                : CatalogDiffKind.Same;
            result.Add(new CatalogDiff(id, name, m.Version, e.Version, kind));
        }

        foreach (var (id, e) in b)
        {
            if (a.ContainsKey(id)) continue;
            var name = string.IsNullOrWhiteSpace(e.Name) ? id : e.Name;
            result.Add(new CatalogDiff(id, name, "", e.Version, CatalogDiffKind.OnlyReference));
        }

        // 差异优先，其次按名称，便于人眼扫。
        return result.OrderBy(x => x.Kind switch
                   {
                       CatalogDiffKind.VersionChanged => 0,
                       CatalogDiffKind.OnlyReference => 1,
                       CatalogDiffKind.OnlyInstalled => 2,
                       _ => 3
                   })
                   .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                   .ToList();
    }

    /// <summary>把已装 Mod 转成参考清单格式（供 Compare 复用，不落盘）。</summary>
    public static List<CatalogEntry> FromInstalled(IEnumerable<ModItem> installed)
        => installed.Select(m => new CatalogEntry(
            Key(m),
            string.IsNullOrWhiteSpace(m.DisplayName) ? m.DirName : m.DisplayName,
            m.Version)).ToList();

    /// <summary>只读扫描一个本地 Mod 目录（里面是一层 Mod 文件夹）。</summary>
    public static List<CatalogEntry> ScanDirectory(string path)
    {
        var result = new List<CatalogEntry>();
        try
        {
            if (!Directory.Exists(path)) return result;
            foreach (var dir in Directory.EnumerateDirectories(path))
            {
                try
                {
                    var item = ModScanner.Identify(dir, true);
                    result.Add(new CatalogEntry(Key(item),
                        string.IsNullOrWhiteSpace(item.DisplayName) ? item.DirName : item.DisplayName,
                        item.Version));
                }
                catch { /* 单个目录读不了就跳过，不影响整体 */ }
            }
        }
        catch { /* 目录不可读时返回已收集的部分 */ }
        return result;
    }

    /// <summary>
    /// 读本地清单 JSON：支持顶层数组，或 { "mods": [...] }；
    /// 每项字段兼容 id / name / version（也兼容 mod_id / display_name / mod_version）。
    /// </summary>
    public static List<CatalogEntry> ReadCatalogFile(string path)
    {
        var result = new List<CatalogEntry>();
        try
        {
            if (!File.Exists(path)) return result;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            JsonElement array = root;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (!root.TryGetProperty("mods", out array) || array.ValueKind != JsonValueKind.Array)
                    return result;
            }
            if (array.ValueKind != JsonValueKind.Array) return result;

            foreach (var el in array.EnumerateArray())
            {
                if (el.ValueKind == JsonValueKind.String)
                {
                    var s = el.GetString() ?? "";
                    if (s.Length > 0) result.Add(new CatalogEntry(s, s, ""));
                    continue;
                }
                if (el.ValueKind != JsonValueKind.Object) continue;
                string Get(params string[] keys)
                {
                    foreach (var k in keys)
                        if (el.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String)
                            return v.GetString() ?? "";
                    return "";
                }
                var id = Get("id", "mod_id");
                var name = Get("name", "display_name", "title");
                var version = Get("version", "mod_version");
                if (id.Length == 0 && name.Length == 0) continue;
                result.Add(new CatalogEntry(id, name.Length > 0 ? name : id, version));
            }
        }
        catch { /* 清单格式不对时返回已解析的部分，不抛给界面 */ }
        return result;
    }

    public static string Render(IEnumerable<CatalogDiff> diffs, string sourceLabel)
    {
        var list = diffs.ToList();
        int Count(CatalogDiffKind k) => list.Count(x => x.Kind == k);
        var sb = new StringBuilder();
        sb.AppendLine($"参考来源：{sourceLabel}");
        sb.AppendLine($"共 {list.Count} 项：版本不同 {Count(CatalogDiffKind.VersionChanged)} · " +
                      $"仅参考 {Count(CatalogDiffKind.OnlyReference)} · " +
                      $"仅已装 {Count(CatalogDiffKind.OnlyInstalled)} · " +
                      $"相同 {Count(CatalogDiffKind.Same)}");
        sb.AppendLine("只读比对：没有覆盖任何 Mod，也没有写入任何文件。");
        sb.AppendLine();
        foreach (var kind in new[]
                 {
                     CatalogDiffKind.VersionChanged, CatalogDiffKind.OnlyReference,
                     CatalogDiffKind.OnlyInstalled, CatalogDiffKind.Same
                 })
            foreach (var d in list.Where(x => x.Kind == kind)) sb.AppendLine(d.Line);
        return sb.ToString().TrimEnd();
    }

    private static string Key(ModItem m)
        => string.IsNullOrWhiteSpace(m.ModId) ? m.DirName : m.ModId;
}
