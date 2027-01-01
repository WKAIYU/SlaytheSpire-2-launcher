using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Sts2Launcher.Services;

/// <summary>检查启动器自身更新的结果。</summary>
public sealed class LauncherUpdateResult
{
    /// <summary>查询流程是否走通（不代表一定有新版本）。</summary>
    public bool Ok { get; set; }

    /// <summary>GitHub 上最新版本是否比当前版本新。</summary>
    public bool HasUpdate { get; set; }

    public string CurrentVersion { get; set; } = "";

    public string LatestVersion { get; set; } = "";

    /// <summary>最新 Release 页面地址（没有时退回 Releases 列表页）。</summary>
    public string ReleaseUrl { get; set; } = "";

    /// <summary>给用户看的结果说明。</summary>
    public string Message { get; set; } = "";
}

/// <summary>
/// 启动器自身更新检查：读取 GitHub Releases 的 latest release，与当前程序集版本比较。
/// 只做版本查询，不自动下载或替换程序。
/// </summary>
public static class LauncherUpdateService
{
    public const string Owner = "WKAIYU";
    public const string Repo = "SlaytheSpire-2-launcher";
    public const string ReleasesUrl = "https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases";

    public static string LatestApiUrl =>
        $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Sts2Launcher");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>把 "v1.9.30" / "1.9.30-beta+1" 规整成 "1.9.30"。</summary>
    public static string NormalizeVersion(string? version)
    {
        var s = (version ?? "").Trim();
        if (s.StartsWith("v", StringComparison.OrdinalIgnoreCase)) s = s[1..];
        int cut = s.IndexOfAny(new[] { '-', '+', ' ' });
        if (cut >= 0) s = s[..cut];
        return s.Trim();
    }

    /// <summary>按数字逐段比较两个版本号：a&lt;b 返回 -1，相等返回 0，a&gt;b 返回 1。</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var pa = ParseParts(a);
        var pb = ParseParts(b);
        int n = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < n; i++)
        {
            int x = i < pa.Length ? pa[i] : 0;
            int y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x < y ? -1 : 1;
        }
        return 0;
    }

    private static int[] ParseParts(string? version) =>
        NormalizeVersion(version)
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => int.TryParse(p, out var n) ? n : 0)
            .ToArray();

    /// <summary>请求 GitHub 最新 Release 并与 currentVersion 比较。</summary>
    public static async Task<LauncherUpdateResult> CheckAsync(
        string? currentVersion, CancellationToken ct = default)
    {
        var cur = NormalizeVersion(currentVersion);
        var res = new LauncherUpdateResult { CurrentVersion = cur, ReleaseUrl = ReleasesUrl };
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestApiUrl);
            using var resp = await Http.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);

            if (resp.StatusCode == HttpStatusCode.NotFound)
            {
                res.Ok = true;
                res.Message = $"还没有发布记录，当前已是最新版本（v{cur}）。";
                return res;
            }
            if (!resp.IsSuccessStatusCode)
            {
                res.Message = (int)resp.StatusCode == 403
                    ? "GitHub 接口访问受限（可能请求过于频繁），请稍后再试。"
                    : $"检查更新失败：GitHub 返回 HTTP {(int)resp.StatusCode}。";
                return res;
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            string tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
            string url = root.TryGetProperty("html_url", out var u) ? (u.GetString() ?? "") : "";
            if (string.IsNullOrWhiteSpace(url)) url = ReleasesUrl;

            var latest = NormalizeVersion(tag);
            res.Ok = true;
            res.LatestVersion = latest;
            res.ReleaseUrl = url;
            res.HasUpdate = latest.Length > 0 && CompareVersions(latest, cur) > 0;
            res.Message = res.HasUpdate
                ? $"发现新版本 v{latest}（当前 v{cur}），可点「前往下载」。"
                : $"已是最新版本（v{cur}）。";
            return res;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            res.Message = "检查更新超时，请检查网络后重试。";
            return res;
        }
        catch (Exception ex)
        {
            res.Message = "检查更新失败：" + ex.Message;
            return res;
        }
    }
}
