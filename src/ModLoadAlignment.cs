using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>一个已启用 Mod 与上次运行日志的对齐结果。</summary>
public sealed class ModAlignmentRow
{
    public string ModName { get; set; } = "";
    public string DirName { get; set; } = "";
    public string State { get; set; } = "";   // 成功 / 失败 / 跳过 / 未加载
    public string Detail { get; set; } = "";
}

public sealed class ModAlignmentResult
{
    public List<ModAlignmentRow> Rows { get; set; } = new();

    /// <summary>装了但日志里没出现加载记录的 Mod 名（「装了但没加载上」）。</summary>
    public List<string> NotLoaded { get; set; } = new();

    public int MatchedCount => Rows.Count(r => r.State != "未加载");

    public string Summary =>
        $"已装 {Rows.Count} 个　·　对上 {MatchedCount} 个　·　未加载 {NotLoaded.Count} 个";
}

/// <summary>
/// 把 godot.log 的加载结果与「当前已启用的 Mod 清单」按 ModId 对齐。
/// 日志里出现的是 Mod 名 / 程序集名，和目录名未必一致，因此做规范化模糊匹配。
/// 纯逻辑，不依赖 WPF，测试工程可直接编译。
/// </summary>
public static class ModLoadAlignment
{
    /// <summary>归一化：取文件名、去扩展名、只保留字母数字与中文，小写。</summary>
    public static string Normalize(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        var name = s.Replace('\\', '/');
        int slash = name.LastIndexOf('/');
        if (slash >= 0) name = name[(slash + 1)..];
        int dot = name.LastIndexOf('.');
        if (dot > 0) name = name[..dot];

        var chars = name.Where(c => char.IsLetterOrDigit(c)).ToArray();
        return new string(chars).ToLowerInvariant();
    }

    /// <summary>日志里的一个名字是否指向这个 Mod。</summary>
    public static bool Matches(string logName, ModItem mod)
    {
        var a = Normalize(logName);
        if (a.Length == 0) return false;

        foreach (var candidate in new[] { mod.ModId, mod.DirName, mod.DisplayName })
        {
            var b = Normalize(candidate);
            if (b.Length == 0) continue;
            if (a.Equals(b, StringComparison.Ordinal)) return true;
            // 日志常写成 "ModName, Version=..." 或 "ModName.dll" 之类，前缀命中即可
            if (a.StartsWith(b, StringComparison.Ordinal) && b.Length >= 4) return true;
            if (b.StartsWith(a, StringComparison.Ordinal) && a.Length >= 4) return true;
        }
        return false;
    }

    public static ModAlignmentResult Align(ModLoadReport report, IEnumerable<ModItem> mods)
    {
        var result = new ModAlignmentResult();
        if (report is null) return result;

        foreach (var mod in mods.Where(m => m.IsEnabled))
        {
            var row = new ModAlignmentRow
            {
                ModName = string.IsNullOrWhiteSpace(mod.DisplayName) ? mod.DirName : mod.DisplayName,
                DirName = mod.DirName,
                State = "未加载",
                Detail = "上次运行的日志里没有这个 Mod 的加载记录"
            };

            // 失败优先，其次跳过，最后成功
            var failed = report.Failed.FirstOrDefault(f => Matches(f.Mod, mod));
            if (!string.IsNullOrEmpty(failed.Mod))
            {
                row.State = "失败";
                row.Detail = failed.Reason;
            }
            else if (report.Skipped.Any(n => Matches(n, mod)))
            {
                row.State = "跳过";
                row.Detail = "首次运行需在游戏弹窗里点「加载 Mod」才会生效";
            }
            else if (report.Loaded.Any(n => Matches(n, mod)))
            {
                row.State = "成功";
                row.Detail = "";
            }

            result.Rows.Add(row);
            if (row.State == "未加载") result.NotLoaded.Add(row.ModName);
        }
        return result;
    }
}
