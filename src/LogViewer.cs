using System.IO;
using System.Linq;
using System.Text;

namespace Sts2Launcher.Services;

/// <summary>
/// 内置日志面板的纯逻辑层：只读地读文件、按关键字过滤、收集崩溃日志。
/// 不做任何写入，不依赖 WPF，方便在 LauncherTests 里断言过滤行为。
/// </summary>
public static class LogViewer
{
    /// <summary>只读地取日志最后 maxLines 行；文件不存在或读失败返回空数组。</summary>
    public static string[] ReadTail(string path, int maxLines = 400)
    {
        try
        {
            if (!File.Exists(path)) return Array.Empty<string>();
            var lines = File.ReadAllLines(path);
            if (maxLines <= 0 || lines.Length <= maxLines) return lines;
            return lines.Skip(lines.Length - maxLines).ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>关键字过滤（不区分大小写）；空关键字返回全部。</summary>
    public static string[] Filter(IEnumerable<string> lines, string? keyword)
    {
        var all = lines as string[] ?? lines.ToArray();
        if (string.IsNullOrWhiteSpace(keyword)) return all;
        var k = keyword.Trim();
        return all.Where(l => l.Contains(k, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    /// <summary>渲染成面板文本；超长时只保留最后 maxLines 行并在开头说明。</summary>
    public static string Render(IEnumerable<string> lines, string? keyword, int maxLines = 400)
    {
        var filtered = Filter(lines, keyword);
        if (filtered.Length == 0) return "（没有匹配的行）";
        var sb = new StringBuilder();
        if (filtered.Length > maxLines)
            sb.AppendLine($"（只显示最后 {maxLines} 行，共 {filtered.Length} 行匹配）");
        var shown = filtered.Length > maxLines
            ? filtered.Skip(filtered.Length - maxLines)
            : filtered;
        foreach (var line in shown) sb.AppendLine(line);
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// 只读收集游戏日志目录里的崩溃 / dump 文件，按修改时间倒序。
    /// 文件名含 crash 或 dump 才算，最多 20 个。
    /// </summary>
    public static string[] FindCrashLogs(string logDir)
    {
        try
        {
            if (!Directory.Exists(logDir)) return Array.Empty<string>();
            return Directory.EnumerateFiles(logDir, "*", SearchOption.AllDirectories)
                .Where(p =>
                {
                    var n = Path.GetFileName(p);
                    return n.Contains("crash", StringComparison.OrdinalIgnoreCase)
                           || n.Contains("dump", StringComparison.OrdinalIgnoreCase);
                })
                .OrderByDescending(p =>
                {
                    try { return File.GetLastWriteTimeUtc(p); }
                    catch { return DateTime.MinValue; }
                })
                .Take(20)
                .ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>把崩溃日志列表渲染成可读文本（含大小与时间）。</summary>
    public static string RenderCrashList(IEnumerable<string> paths)
    {
        var list = paths.ToArray();
        if (list.Length == 0) return "（没有发现 crash / dump 文件）";
        var sb = new StringBuilder();
        sb.AppendLine($"发现 {list.Length} 个崩溃 / 诊断文件：");
        foreach (var p in list)
        {
            string size, time;
            try { size = $"{new FileInfo(p).Length / 1024.0:F1} KB"; }
            catch { size = "?"; }
            try { time = File.GetLastWriteTime(p).ToString("yyyy-MM-dd HH:mm:ss"); }
            catch { time = "?"; }
            sb.AppendLine($"[{time}]  {size}  {p}");
        }
        return sb.ToString().TrimEnd();
    }
}
