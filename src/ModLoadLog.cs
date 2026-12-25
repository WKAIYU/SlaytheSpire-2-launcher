using System.IO;
using System.Text.RegularExpressions;

namespace Sts2Launcher.Services;

/// <summary>一次游戏启动后，mod 的实际加载结果。</summary>
public sealed class ModLoadReport
{
    public string GameVersion { get; set; } = "";
    public List<string> ManifestsFound { get; set; } = new();
    public List<string> Loaded { get; set; } = new();
    public List<(string Mod, string Reason)> Failed { get; set; } = new();
    public List<string> Skipped { get; set; } = new();
    public List<string> OtherErrors { get; set; } = new();
    public DateTime? LastRun { get; set; }

    public bool HasReport => Loaded.Count > 0 || Failed.Count > 0 || Skipped.Count > 0;

    public string Summary =>
        $"识别 {ManifestsFound.Count} 个清单　·　成功 {Loaded.Count}　·　失败 {Failed.Count}"
        + (Skipped.Count > 0 ? $"　·　跳过 {Skipped.Count}" : "");
}

/// <summary>
/// 读取游戏日志，还原 mod 的真实加载情况。
/// 游戏把每个 mod 的加载结果都写进 godot.log，这是唯一可靠的判据。
/// </summary>
public static class ModLoadLog
{
    public static string LogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SlayTheSpire2", "logs", "godot.log");

    private static readonly Regex ReInit = new(@"Calling initializer method of type (\S+) for (\S+),",
        RegexOptions.Compiled);
    private static readonly Regex ReDone = new(@"Finished mod initialization for '([^']+)'",
        RegexOptions.Compiled);
    private static readonly Regex ReFail = new(@"Exception thrown when calling mod initializer of type (\S+):",
        RegexOptions.Compiled);
    private static readonly Regex ReSkip = new(@"Skipping loading mod (.+?),", RegexOptions.Compiled);
    private static readonly Regex ReManifest = new(@"Found mod manifest file (.+?)\s*$",
        RegexOptions.Compiled | RegexOptions.Multiline);
    private static readonly Regex ReVersion = new(@"Release Version: (\S+)", RegexOptions.Compiled);

    public static ModLoadReport Read()
    {
        var report = new ModLoadReport();
        var path = LogPath;
        if (!File.Exists(path)) return report;

        string text;
        try { text = File.ReadAllText(path); }
        catch { return report; }

        try { report.LastRun = File.GetLastWriteTime(path); } catch { }

        foreach (Match m in ReManifest.Matches(text))
        {
            var p = m.Groups[1].Value.Trim();
            report.ManifestsFound.Add(p);
        }

        var v = ReVersion.Match(text);
        if (v.Success) report.GameVersion = v.Groups[1].Value;

        // 失败：按 mod 名记录
        var failTypes = new List<string>();
        foreach (Match m in ReFail.Matches(text))
            failTypes.Add(m.Groups[1].Value);

        // 找出失败类型对应的 mod（从 "Calling initializer ... for X" 里反查）
        var typeToMod = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in ReInit.Matches(text))
            typeToMod[m.Groups[1].Value] = m.Groups[2].Value;

        foreach (var t in failTypes)
        {
            var modName = typeToMod.TryGetValue(t, out var mm) ? mm : t;
            report.Failed.Add((modName, ReasonFor(text, t)));
        }

        foreach (Match m in ReDone.Matches(text))
        {
            var name = m.Groups[1].Value;
            if (!report.Loaded.Contains(name)) report.Loaded.Add(name);
        }

        foreach (Match m in ReSkip.Matches(text))
        {
            var name = m.Groups[1].Value.Trim();
            if (!report.Skipped.Contains(name)) report.Skipped.Add(name);
        }

        // 其它与 mod 相关的错误行
        foreach (var line in text.Split('\n'))
        {
            if (!line.Contains("[ERROR]")) continue;
            if (line.Contains("mod initializer")) continue;
            if (line.Contains("Steamworks")) continue;
            if (line.Contains("Error deleting path")) continue;
            if (!line.Contains("mod") && !line.Contains("Mod") && !line.Contains("Harmony")
                && !line.Contains("patch")) continue;
            var t = line.Trim();
            if (!report.OtherErrors.Contains(t)) report.OtherErrors.Add(t);
        }

        return report;
    }

    /// <summary>从日志里找出这个初始化失败的具体异常原因。</summary>
    private static string ReasonFor(string text, string typeName)
    {
        var idx = text.IndexOf("Exception thrown when calling mod initializer of type " + typeName,
            StringComparison.Ordinal);
        if (idx < 0) return "初始化异常（详情见游戏日志）";

        // 取接下来 600 字符里的第一行异常信息
        var seg = text.Substring(idx, Math.Min(900, text.Length - idx));
        var lines = seg.Split('\n');
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l.Contains("--->"))
                return l.Replace("--->", "").Trim();
        }
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l.StartsWith("System.") || l.StartsWith("HarmonyLib.")) return l;
        }
        return "初始化异常（详情见游戏日志）";
    }
}
