using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// Nexus 免费用户下载：需要网站在网页点「下载」时签发的限时凭证
/// （key / expires / user_id），通常由 nxm:// 下载链接携带。
/// 本服务只负责解析用户粘贴的链接，并用凭证调用官方 v3 download-link 换取 CDN 直链；
/// 不伪造、不破解 key。凭证跟具体文件绑定且限时，过期或文件不符需重新从网页获取。
/// </summary>
public static class NexusDownloadService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Sts2Launcher/1.4.1";

    public sealed class Credential
    {
        public string Key = "";
        public long Expires;
        public string UserId = "";
        public string GameDomain = "";
        public string ModId = "";       // game-scoped mod id
        public string FileScopedId = ""; // game-scoped file version id（download-link 路径参数）
        public bool Valid => !string.IsNullOrEmpty(Key) && Expires > 0 && !string.IsNullOrEmpty(FileScopedId);
    }

    /// <summary>
    /// 解析下载链接。支持两类：
    ///   nxm://slaythespire2/mods/103/files/6496?key=xxx&amp;expires=123&amp;user_id=456
    ///   https://www.nexusmods.com/slaythespire2/mods/103?tab=files&file_id=6496&key=... (少见，主要支持 nxm)
    /// </summary>
    public static Credential Parse(string? link)
    {
        var c = new Credential();
        if (string.IsNullOrWhiteSpace(link)) return c;
        var s = link.Trim();
        try
        {
            // nxm:// 用 Uri 解析；把 nxm:// 换成 http:// 便于取 host/path/query
            if (s.StartsWith("nxm://", StringComparison.OrdinalIgnoreCase))
                s = "http://" + s[6..];
            var uri = new Uri(s, UriKind.Absolute);
            c.GameDomain = uri.Host.ToLowerInvariant();
            var parts = uri.AbsolutePath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            // mods/{modId}/files/{fileId}
            for (int i = 0; i < parts.Length - 1; i++)
            {
                if (parts[i].Equals("mods", StringComparison.OrdinalIgnoreCase)) c.ModId = parts[i + 1];
                if (parts[i].Equals("files", StringComparison.OrdinalIgnoreCase)) c.FileScopedId = parts[i + 1];
            }
            var q = ParseQuery(uri.Query);
            c.Key = q.GetValueOrDefault("key") ?? "";
            long.TryParse(q.GetValueOrDefault("expires"), out var exp); c.Expires = exp;
            c.UserId = q.GetValueOrDefault("user_id") ?? "";
        }
        catch (Exception ex) { Log.Write("解析 nxm 链接失败: " + ex.Message); }
        return c;
    }

    public sealed class Result
    {
        public bool Ok { get; set; }
        public string FilePath { get; set; } = "";
        public string Message { get; set; } = "";
    }

    /// <summary>用凭证换取签名 CDN 链接并下载 zip 到临时文件。</summary>
    public static async Task<Result> DownloadAsync(
        Credential cred, string apiKey, IProgress<string>? progress = null,
        CancellationToken ct = default, string currentModId = "")
    {
        // 没有粘贴 nxm 链接时：用后台 WebView2 浏览器（登录态）自动换取下载凭证
        if (!cred.Valid)
        {
            if (!NexusBrowserService.IsLoggedIn())
                return new Result { Message = "尚未登录 Nexus。请在设置里点「登录 Nexus」后重试，或粘贴 nxm 下载链接。" };

            string modId = string.IsNullOrEmpty(cred.ModId) ? currentModId : cred.ModId;
            if (string.IsNullOrWhiteSpace(modId))
                return new Result { Message = "无法确定 Mod ID，请粘贴 nxm 下载链接。" };
            // 从 API 拿该 Mod 主文件的 game-scoped file id
            string fileId = string.IsNullOrEmpty(cred.FileScopedId)
                ? await GetPrimaryFileId(modId, apiKey, ct) : cred.FileScopedId;
            if (string.IsNullOrWhiteSpace(fileId))
                return new Result { Message = "无法获取文件 ID，请确认已填写 Nexus API Key，或粘贴 nxm 下载链接。" };

            progress?.Report("后台浏览器正在获取下载地址…");
            var got = await NexusBrowserService.GetDownloadUrlAsync(modId, fileId, ct);
            if (!got.Ok) return new Result { Message = got.Message };
            // 新版站点直接返回签名 CDN 直链，直接用它下载（不再走 v3 download-link / nxm 解析）
            if (got.NxmUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                return await DownloadFromUrlAsync(got.NxmUrl, progress, ct);
            cred = Parse(got.NxmUrl); // 兼容：若返回的是 nxm:// 链接
        }

        try
        {
            if (!cred.Valid)
                return new Result { Message = "Nexus 下载链接无效或未登录。请在设置里点「登录 Nexus」，或粘贴 nxm 下载链接。" };
            if (cred.Expires < DateTimeOffset.UtcNow.ToUnixTimeSeconds())
                return new Result { Message = "Nexus 下载链接已过期，请从网页重新点下载并复制新链接。" };
            if (string.IsNullOrWhiteSpace(apiKey))
                return new Result { Message = "请先在设置里填写 Nexus API Key。" };

            string game = string.IsNullOrEmpty(cred.GameDomain) ? "slaythespire2" : cred.GameDomain;
            string linkUrl = $"https://api.nexusmods.com/v3/games/{game}/mod-file-versions/{cred.FileScopedId}/download-link" +
                $"?key={Uri.EscapeDataString(cred.Key)}&expires={cred.Expires}";

            progress?.Report("向 Nexus 换取下载链接…");
            using (var req = new HttpRequestMessage(HttpMethod.Get, linkUrl))
            {
                req.Headers.UserAgent.ParseAdd(UA);
                req.Headers.Accept.ParseAdd("application/json");
                req.Headers.Add("apikey", apiKey.Trim());
                req.Headers.Add("Application-Name", "Sts2Launcher");
                req.Headers.Add("Application-Version", "1.4.1");
                using var resp = await Http.SendAsync(req, ct);
                if ((int)resp.StatusCode == 400)
                    return new Result { Message = "Nexus 下载凭证无效（可能文件不匹配），请从该 Mod 页面重新点下载复制链接。" };
                if ((int)resp.StatusCode == 403)
                    return new Result { Message = "Nexus 拒绝下载：凭证无权限或文件受限，请重新从网页获取下载链接。" };
                if ((int)resp.StatusCode == 410)
                    return new Result { Message = "Nexus 下载凭证已失效，请从网页重新点下载。" };
                resp.EnsureSuccessStatusCode();
                using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
                var data = doc.RootElement.GetProperty("data");
                string? dlUrl = null;
                if (data.TryGetProperty("links", out var links) && links.ValueKind == JsonValueKind.Array)
                    foreach (var l in links.EnumerateArray())
                        if (!string.IsNullOrEmpty(GetStr(l, "url"))) { dlUrl = GetStr(l, "url"); break; }
                if (string.IsNullOrEmpty(dlUrl))
                    return new Result { Message = "Nexus 未返回可用的下载地址。" };

                return await DownloadFromUrlAsync(dlUrl, progress, ct);
            }
        }
        catch (OperationCanceledException) { return new Result { Message = "已取消下载" }; }
        catch (Exception ex)
        {
            Log.Write("Nexus 凭证下载失败: " + ex.Message);
            return new Result { Message = "Nexus 下载失败：" + ex.Message };
        }
    }

    /// <summary>从签名 CDN 直链下载文件到临时目录（签名 URL 一次有效，需立即下载）。</summary>
    private static async Task<Result> DownloadFromUrlAsync(
        string url, IProgress<string>? progress, CancellationToken ct)
    {
        try
        {
            progress?.Report("正在下载 Mod 压缩包…");
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(UA);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            string ext = (resp.Content.Headers.ContentType?.MediaType ?? "").Contains("zip") ? ".zip"
                : url.ToLowerInvariant().Contains(".7z") ? ".7z"
                : url.ToLowerInvariant().Contains(".rar") ? ".rar" : ".zip";
            string tempDir = Path.Combine(Path.GetTempPath(), "sts2launcher_downloads");
            Directory.CreateDirectory(tempDir);
            string path = Path.Combine(tempDir, Guid.NewGuid().ToString("N") + ext);
            long total = resp.Content.Headers.ContentLength ?? 0, written = 0;
            await using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            {
                var buf = new byte[81920]; int n;
                while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    written += n;
                    if (total > 0 && written % (2 * 1024 * 1024) < buf.Length)
                        progress?.Report($"已下载 {written / 1024 / 1024} / {total / 1024 / 1024} MB…");
                }
            }
            return new Result { Ok = true, FilePath = path, Message = $"已下载（{written / 1024 / 1024.0:F1} MB）" };
        }
        catch (Exception ex)
        {
            Log.Write("Nexus CDN 下载失败: " + ex.Message);
            return new Result { Message = "下载失败：" + ex.Message };
        }
    }

    /// <summary>从详情接口拿主文件的 game-scoped file id（download-link / nxm 都需要它）。</summary>
    private static async Task<string> GetPrimaryFileId(string modId, string apiKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) return "";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.nexusmods.com/v3/games/slaythespire2/mods/{modId}");
            req.Headers.Add("apikey", apiKey.Trim());
            req.Headers.UserAgent.ParseAdd(UA);
            req.Headers.Accept.ParseAdd("application/json");
            using var resp = await Http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var data = doc.RootElement.GetProperty("data");
            if (data.TryGetProperty("main_file_version", out var mf) && mf.ValueKind == JsonValueKind.Object)
                return GetStr(mf, "game_scoped_id");
        }
        catch (Exception ex) { Log.Write("获取主文件 ID 失败: " + ex.Message); }
        return "";
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2) d[Uri.UnescapeDataString(kv[0])] = Uri.UnescapeDataString(kv[1]);
        }
        return d;
    }

    private static string GetStr(JsonElement o, string key)
        => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";
}
