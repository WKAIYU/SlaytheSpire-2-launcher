using System;
using System.Collections.Generic;
using System.IO;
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

    /// <summary>Release 里匹配到的安装包文件名（如 StS2Launcher-1.9.31-Setup.exe）。</summary>
    public string InstallerName { get; set; } = "";

    /// <summary>安装包下载地址；没有匹配到安装包时为空。</summary>
    public string InstallerUrl { get; set; } = "";

    public long InstallerSize { get; set; }
}

/// <summary>下载更新安装包的结果。</summary>
public sealed class LauncherDownloadResult
{
    public bool Ok { get; set; }

    public string FilePath { get; set; } = "";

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
    private static readonly HttpClient DownloadHttp = CreateDownloadClient();

    private static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Sts2Launcher");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    private static HttpClient CreateDownloadClient()
    {
        // 安装包约 60 MB，不能用接口查询的 15 秒超时
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Sts2Launcher");
        return c;
    }

    /// <summary>更新安装包下载到本机的临时目录。</summary>
    public static string UpdateTempDir => Path.Combine(Path.GetTempPath(), "StS2Launcher-update");

    /// <summary>
    /// 从 Release 的附件里挑安装包：优先名字带 Setup 的 .exe，其次任意 .exe；
    /// 便携版 zip 不会被选中。返回 null 表示没有可自动安装的附件。
    /// </summary>
    public static (string Name, string Url, long Size)? SelectInstallerAsset(
        IEnumerable<(string Name, string Url, long Size)> assets)
    {
        var list = (assets ?? Enumerable.Empty<(string Name, string Url, long Size)>())
            .Where(a => !string.IsNullOrWhiteSpace(a.Name) && !string.IsNullOrWhiteSpace(a.Url))
            .ToList();
        if (list.Count == 0) return null;

        var setup = list.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
            a.Name.IndexOf("Setup", StringComparison.OrdinalIgnoreCase) >= 0);
        if (!string.IsNullOrEmpty(setup.Name)) return setup;

        var exe = list.FirstOrDefault(a =>
            a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(exe.Name)) return exe;

        return null;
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

            // 解析 Release 附件，找出可自动下载的安装包
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                var assets = new List<(string Name, string Url, long Size)>();
                foreach (var a in assetsEl.EnumerateArray())
                {
                    string an = a.TryGetProperty("name", out var pn) ? (pn.GetString() ?? "") : "";
                    string au = a.TryGetProperty("browser_download_url", out var pu) ? (pu.GetString() ?? "") : "";
                    long sz = a.TryGetProperty("size", out var ps) && ps.TryGetInt64(out var sv) ? sv : 0;
                    assets.Add((an, au, sz));
                }
                var pick = SelectInstallerAsset(assets);
                if (pick.HasValue)
                {
                    res.InstallerName = pick.Value.Name;
                    res.InstallerUrl = pick.Value.Url;
                    res.InstallerSize = pick.Value.Size;
                }
            }

            res.Message = res.HasUpdate
                ? $"发现新版本 v{latest}（当前 v{cur}）。"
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

    /// <summary>
    /// 从 GitHub 下载最新版安装包到临时目录（%TEMP%\StS2Launcher-update\），
    /// 下载完成后返回本地路径，供调用方启动安装向导。
    /// </summary>
    public static async Task<LauncherDownloadResult> DownloadInstallerAsync(
        LauncherUpdateResult update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (update == null || string.IsNullOrWhiteSpace(update.InstallerUrl))
            return new LauncherDownloadResult { Message = "最新版本没有提供可自动下载的安装包，请点「前往下载」手动下载。" };

        string name = Path.GetFileName(update.InstallerName);
        if (string.IsNullOrWhiteSpace(name) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = $"StS2Launcher-{update.LatestVersion}-Setup.exe";

        try
        {
            Directory.CreateDirectory(UpdateTempDir);
            string target = Path.Combine(UpdateTempDir, name);
            string part = target + ".part";

            using var req = new HttpRequestMessage(HttpMethod.Get, update.InstallerUrl);
            using var resp = await DownloadHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
                return new LauncherDownloadResult { Message = $"下载更新包失败：GitHub 返回 HTTP {(int)resp.StatusCode}。" };

            long total = resp.Content.Headers.ContentLength ?? update.InstallerSize;
            progress?.Report(0);
            using (var src = await resp.Content.ReadAsStreamAsync(ct))
            using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
            {
                var buf = new byte[1 << 16];
                long done = 0;
                int n;
                while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                {
                    await dst.WriteAsync(buf, 0, n, ct);
                    done += n;
                    if (total > 0) progress?.Report(Math.Min(1.0, (double)done / total));
                }
            }

            if (total > 0 && new FileInfo(part).Length < total)
            {
                try { File.Delete(part); } catch { }
                return new LauncherDownloadResult { Message = "下载不完整，请重试。" };
            }

            if (File.Exists(target)) File.Delete(target);
            File.Move(part, target);
            progress?.Report(1);
            return new LauncherDownloadResult { Ok = true, FilePath = target, Message = "更新包下载完成。" };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new LauncherDownloadResult { Message = "下载更新包超时，请检查网络后重试。" };
        }
        catch (Exception ex)
        {
            return new LauncherDownloadResult { Message = "下载更新包失败：" + ex.Message };
        }
    }
}
