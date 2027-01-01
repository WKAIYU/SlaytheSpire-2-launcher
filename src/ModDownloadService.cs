using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>下载页的四条线路。</summary>
public enum ModSource { ThreeDM, Nexus, Apricity, WanJia }

/// <summary>线路自检状态。</summary>
public enum LineHealthState
{
    /// <summary>还没检测。</summary>
    Unknown,
    /// <summary>正在检测。</summary>
    Checking,
    /// <summary>浏览与下载都通。</summary>
    Ok,
    /// <summary>能浏览，但下载这一步不通（站点后端挂了 / 需要登录）。</summary>
    Degraded,
    /// <summary>连浏览都不通。</summary>
    Down,
    /// <summary>本机没配好（例如没填 API Key），不算故障。</summary>
    NotConfigured
}

/// <summary>一条线路的自检结果。UI 直接绑定这三个字段。</summary>
public sealed class LineCheckResult
{
    public ModSource Source { get; set; }
    public LineHealthState State { get; set; } = LineHealthState.Unknown;
    /// <summary>一句话说明（显示在状态条里）。</summary>
    public string Detail { get; set; } = "";
    /// <summary>鼠标悬停时的完整说明。</summary>
    public string Tooltip { get; set; } = "";
}

/// <summary>
/// 下载页顶部「线路自检」状态条的一项。自检结果异步回来时逐项刷新，
/// 所以要做属性通知（只改这几个字段，列表就地更新，不用重建）。
/// </summary>
public sealed class LineHealthItem : System.ComponentModel.INotifyPropertyChanged
{
    public ModSource Source { get; init; }
    public string Name { get; init; } = "";

    private LineHealthState _state = LineHealthState.Unknown;
    public LineHealthState State
    {
        get => _state;
        set
        {
            if (_state == value) return;
            _state = value;
            Raise(nameof(State));
            Raise(nameof(StateText));
        }
    }

    private string _tooltip = "";
    public string Tooltip
    {
        get => _tooltip;
        set { if (_tooltip == value) return; _tooltip = value; Raise(nameof(Tooltip)); }
    }

    /// <summary>状态条上显示的短文字（详细原因放 Tooltip，避免挤爆一行）。</summary>
    public string StateText => State switch
    {
        LineHealthState.Checking => "检测中",
        LineHealthState.Ok => "正常",
        LineHealthState.Degraded => "下载不通",
        LineHealthState.Down => "不可用",
        LineHealthState.NotConfigured => "未配置",
        _ => "未检测"
    };

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
}

/// <summary>归一后的 Mod 卡片：四条线路适配成同一结构供 UI 绑定。</summary>
public sealed class ModCardItem
{
    public string Name { get; set; } = "";
    public string ImageUrl { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Author { get; set; } = "";
    public long Downloads { get; set; }
    public string DetailUrl { get; set; } = "";
    public ModSource Source { get; set; }
    public string Id { get; set; } = "";

    /// <summary>本机是否已安装同名 Mod（下载页卡片标「已下载」用）。</summary>
    public bool IsInstalled { get; set; }

    public string DownloadsText => Downloads >= 10000
        ? $"{Downloads / 10000.0:F1} 万" : Downloads.ToString();

    /// <summary>图片异步加载失败时的首字母占位色（按来源区分，跟随主题由 UI 处理）。</summary>
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "?" : Name.Trim()[0].ToString().ToUpperInvariant();
}

/// <summary>下载页「已下载」标记的名称匹配工具：规范化后比较，忽略空格/标点/大小写/版本符。</summary>
public static class InstalledNameMatcher
{
    public static string Normalize(string s)
    {
        var sb = new StringBuilder();
        foreach (char ch in (s ?? "").ToLowerInvariant())
            if (char.IsLetterOrDigit(ch) || ch >= '\u4e00') sb.Append(ch);
        return sb.ToString();
    }

    /// <summary>卡片名是否与任一已装 Mod 名匹配（双向包含，规范化后至少 4 字符）。</summary>
    public static bool Matches(string cardName, IEnumerable<string> installedNames)
    {
        string n = Normalize(cardName);
        if (n.Length < 4) return false;
        foreach (var raw in installedNames)
        {
            string i = Normalize(raw);
            if (i.Length >= 4 && (i.Contains(n) || n.Contains(i))) return true;
        }
        return false;
    }
}

/// <summary>下载结果：成功时 FilePath 是本地临时文件路径；失败时 Message 说明原因。
/// NeedBrowser=true 表示该线路无法程序直下，需要在浏览器打开原站手动下载。</summary>
public sealed class ModDownloadResult
{
    public bool Ok { get; set; }
    public bool NeedBrowser { get; set; }
    public string FilePath { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Message { get; set; } = "";
    /// <summary>失败原因是线路后端不可用（不是条目或用户的问题），UI 用警示色显示。</summary>
    public bool SiteDown { get; set; }
    public long SizeBytes { get; set; }
    public string SizeText => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / 1024.0 / 1024.0:F1} MB" : $"{SizeBytes / 1024.0:F0} KB";
}

/// <summary>Mod 详情：详情面板展示用，四条线路归一后的结构。</summary>
public sealed class ModDetail
{
    public string Name { get; set; } = "";
    public string ImageUrl { get; set; } = "";
    public List<string> Gallery { get; set; } = new();
    public string Author { get; set; } = "";
    public string Version { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Description { get; set; } = "";
    public long Downloads { get; set; }
    public string UpdatedText { get; set; } = "";
    public string Type { get; set; } = "";
    public string DetailUrl { get; set; } = "";
    public ModSource Source { get; set; }

    public string DownloadsText => Downloads >= 10000
        ? $"{Downloads / 10000.0:F1} 万" : Downloads.ToString();
}

/// <summary>一次抓取的结果：卡片列表 + 是否还有下一页 + 状态消息。</summary>
/// <summary>
/// 站点上一个 Mod 的「内容版本」信息。
/// 尖塔补给站没有语义版本号（Steam 创意工坊本身就没有版本字段），
/// 它给的是 contentVersion（形如 v1795977127-dfe7dee3…，前半是该条目在 Steam 的最后更新时间戳）
/// 与 updatedAt；检查更新就靠这两个值判断站点内容有没有变。
/// </summary>
public sealed class SiteItemInfo
{
    public bool Ok { get; set; }
    public string Title { get; set; } = "";
    public string ContentVersion { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public DateTime? UpdatedAtUtc { get; set; }
    public string DetailUrl { get; set; } = "";
    public long FileSizeBytes { get; set; }
}

public sealed class ModFetchResult
{    public List<ModCardItem> Cards { get; set; } = new();
    public bool HasMore { get; set; }
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>
/// Mod 下载页的统一服务：把四个网站各自的 API / 分页 / 字段适配成一致的 ModCardItem。
/// 线路 1 3DM：POST /api/search/getModlist {page,pageSize,gameId:[497],search}
/// 线路 2 Nexus：POST /v3/mods/search（v1 的 mods.json 已废弃返回 404；需 apikey）
/// 线路 3 尖塔补给站：GET /api/workshop/mods?appId=2868840&page=&pageSize=24&sort=subscriptions&query=
/// 线路 4 玩家动力：GET api.wanjiadongli.com/www/games/33708/mods?gameId=33708&size=18&keyword=&marker=
///   游标分页：用 marker 取下一页；这里用字典缓存 page->marker 以对外提供数字页码。
/// </summary>
public static class ModDownloadService
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(20)
    };
    private const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Sts2Launcher/1.3.6";

    // 玩家动力游标分页：线路 + 关键词 -> (页码 -> marker)
    private static readonly Dictionary<string, Dictionary<int, string>> WanJiaMarkers = new();

    public static string SourceName(ModSource s) => s switch
    {
        ModSource.ThreeDM => "3DM",
        ModSource.Nexus => "Nexus Mods",
        ModSource.Apricity => "尖塔补给站",
        ModSource.WanJia => "玩家动力",
        _ => s.ToString()
    };

    /// <summary>抓取指定线路的一页。keyword 为空表示不搜索。nexusKey 仅 Nexus 线路需要。</summary>
    public static async Task<ModFetchResult> FetchAsync(
        ModSource source, int page, string keyword, string nexusKey, CancellationToken ct = default)
    {
        if (page < 1) page = 1;
        keyword = keyword?.Trim() ?? "";
        try
        {
            return source switch
            {
                ModSource.ThreeDM => await Fetch3dm(page, keyword, ct),
                ModSource.Nexus => await FetchNexus(page, keyword, nexusKey, ct),
                ModSource.Apricity => await FetchApricity(page, keyword, ct),
                ModSource.WanJia => await FetchWanJia(page, keyword, ct),
                _ => Fail("未知线路")
            };
        }
        catch (OperationCanceledException) { return Fail("已取消"); }
        catch (Exception ex)
        {
            Log.Write($"抓取 {SourceName(source)} 失败: {ex.Message}");
            return Fail("网络请求失败：" + ex.Message);
        }
    }

    private static ModFetchResult Fail(string msg) => new() { Ok = false, Message = msg };

    // ---------- 线路自检 ----------
    /// <summary>
    /// 检测一条线路现在能不能用，只回答两个问题：能不能列出内容、能不能下载。
    /// 每条线路只取 1 条数据，正常 1 秒内出结果；尖塔补给站还要额外探一次它的下载接口
    /// （站点卡住时约 10 秒，且结论会被缓存，不会反复等）。
    /// 返回结果而不直接改 UI 状态：调用方在 UI 线程统一套用，避免跨线程改绑定属性。
    /// </summary>
    public static async Task<LineCheckResult> CheckLineAsync(
        ModSource source, string nexusKey, CancellationToken ct, bool force = false)
    {
        var r = new LineCheckResult { Source = source };
        try
        {
            switch (source)
            {
                case ModSource.ThreeDM:
                    await Probe3dm(ct);
                    r.State = LineHealthState.Ok;
                    r.Detail = "可浏览 · 可直下";
                    r.Tooltip = "3DM 线路正常：能列出 Mod，也能在启动器里直接下载安装。";
                    break;

                case ModSource.Nexus:
                    if (string.IsNullOrWhiteSpace(nexusKey))
                    {
                        r.State = LineHealthState.NotConfigured;
                        r.Detail = "未填 API Key";
                        r.Tooltip = "Nexus 需要 API Key 才能浏览：设置 → 通用 → Nexus API Key。";
                        break;
                    }
                    await ProbeNexus(nexusKey, ct);
                    r.State = LineHealthState.Ok;
                    r.Detail = "可浏览 · 需登录";
                    r.Tooltip = "Nexus 线路正常：能浏览与搜索。下载免费账号需要先在设置里登录 Nexus。";
                    break;

                case ModSource.Apricity:
                    // 尖塔补给站：直接读取它自带的服务状态页 /health 内容，不再逐个探测列表与下载接口
                    var health = await ProbeApricityHealth(ct);
                    r.State = health.State;
                    r.Detail = health.Detail;
                    r.Tooltip = health.Tooltip;
                    break;

                case ModSource.WanJia:
                    await ProbeWanJia(ct);
                    r.State = LineHealthState.Ok;
                    r.Detail = "可浏览 · 无直下";
                    r.Tooltip = "玩家动力线路正常：能列出 Mod，但它没有公开下载接口，只能到原站下载。";
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            r.State = LineHealthState.Down;
            r.Detail = "检测超时";
            r.Tooltip = "检测超时，可点「重新检测」再试一次。";
        }
        catch (Exception ex)
        {
            r.State = LineHealthState.Down;
            r.Detail = "不可用";
            r.Tooltip = "连不上这条线路：" + ex.Message;
            Log.Write($"线路自检失败 {SourceName(source)}: {ex.Message}");
        }
        return r;
    }

    private static async Task Probe3dm(CancellationToken ct)
    {
        var body = new { page = 1, pageSize = 1, gameId = new[] { 497 }, order = 1, search = "" };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://mod.3dmgame.com/api/search/getModlist")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.UserAgent.ParseAdd(UA);
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        if (!doc.RootElement.TryGetProperty("success", out var ok) || !ok.GetBoolean())
            throw new InvalidOperationException("接口返回 success=false");
    }

    private static async Task ProbeNexus(string key, CancellationToken ct)
    {
        var body = new
        {
            filters = new { games = new[] { "slaythespire2" } },
            sort = new { field = "downloads", direction = "desc" },
            pagination = new { type = "page", page = 1, page_size = 1 }
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.nexusmods.com/v3/mods/search")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        req.Headers.UserAgent.ParseAdd(UA);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Add("apikey", key.Trim());
        using var resp = await Http.SendAsync(req, ct);
        if ((int)resp.StatusCode == 401) throw new InvalidOperationException("API Key 无效，请在设置里重新填写");
        resp.EnsureSuccessStatusCode();
    }

    /// <summary>尖塔补给站：读取官方服务状态页 https://workshop.apricityx.top/health 的内容判断健康状态。</summary>
    private static async Task<(LineHealthState State, string Detail, string Tooltip)> ProbeApricityHealth(CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ApricityHealthUrl);
        req.Headers.UserAgent.ParseAdd(UA);
        req.Headers.Accept.ParseAdd("text/html,application/xhtml+xml");
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        var html = await resp.Content.ReadAsStringAsync(ct);
        return ParseApricityHealth(html);
    }

    public const string ApricityHealthUrl = "https://workshop.apricityx.top/health";

    /// <summary>
    /// 解析尖塔补给站 /health 页面：
    /// 横幅 &lt;section class="is-operational health-banner"&gt; 给出整体状态（is-operational / is-degraded / is-outage），
    /// 同时抓取标题、说明、正常组件数与近 24 小时可用率放进提示里。
    /// </summary>
    public static (LineHealthState State, string Detail, string Tooltip) ParseApricityHealth(string html)
    {
        html ??= "";
        bool ok = false, degraded = false, outage = false;

        var banner = Regex.Match(html, @"<section[^>]*class=""([^""]*health-banner[^""]*)""", RegexOptions.IgnoreCase);
        if (banner.Success)
        {
            var cls = banner.Groups[1].Value;
            ok = cls.Contains("is-operational", StringComparison.OrdinalIgnoreCase);
            degraded = cls.Contains("is-degraded", StringComparison.OrdinalIgnoreCase);
            outage = cls.Contains("is-outage", StringComparison.OrdinalIgnoreCase);
        }
        if (!ok && !degraded && !outage)
        {
            // 兜底：页面内嵌数据里的整体状态字段，如 "OPERATIONAL","所有系统运行正常","..."
            var m = Regex.Match(html, @"""(OPERATIONAL|DEGRADED|OUTAGE)"",""[^""]*""");
            if (m.Success)
            {
                var v = m.Groups[1].Value;
                ok = v == "OPERATIONAL";
                degraded = v == "DEGRADED";
                outage = v == "OUTAGE";
            }
        }
        if (!ok && !degraded && !outage)
            throw new InvalidOperationException("服务状态页内容无法识别（没有找到运行状态）");

        string headline = HtmlText(html, @"<h2[^>]*>([\s\S]*?)</h2>");
        string summary = HtmlText(html, @"<p[^>]*>([\s\S]*?)</p>");
        string avail = Regex.Match(html, @"近\s*24\s*小时综合可用率\s*</dt>\s*<dd>([^<]+)</dd>").Groups[1].Value.Trim();
        string comp = Regex.Match(html, @"正常组件\s*</dt>\s*<dd>([^<]+)</dd>").Groups[1].Value.Trim();
        string extra = "";
        if (comp.Length > 0 || avail.Length > 0)
            extra = "\n" + (comp.Length > 0 ? $"正常组件 {comp}" : "") +
                    (avail.Length > 0 ? $"　近 24 小时综合可用率 {avail}" : "");

        if (headline.Length == 0)
            headline = ok ? "所有系统运行正常" : degraded ? "部分服务异常" : "服务中断";
        string head = headline;
        string sum = summary.Length > 0 ? "。" + summary : "";
        if (ok)
            return (LineHealthState.Ok, "运行正常", $"尖塔补给站服务状态页显示：{head}{sum}{extra}");
        if (outage)
            return (LineHealthState.Down, "服务中断", $"尖塔补给站服务状态页显示：{head}{sum}{extra}");
        return (LineHealthState.Degraded, "部分异常", $"尖塔补给站服务状态页显示：{head}{sum}{extra}");
    }

    private static string HtmlText(string html, string pattern)
    {
        var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase);
        if (!m.Success) return "";
        var s = Regex.Replace(m.Groups[1].Value, @"<[^>]+>", " ");
        s = WebUtility.HtmlDecode(s);
        return Regex.Replace(s, @"\s+", " ").Trim();
    }

    private static async Task ProbeWanJia(CancellationToken ct)
    {
        var url = "https://api.wanjiadongli.com/www/games/33708/mods?gameId=33708&size=1";
        using var doc = JsonDocument.Parse(await GetText(url, null, ct));
        if (doc.RootElement.GetProperty("code").GetInt32() != 200)
            throw new InvalidOperationException("接口返回 code≠200");
    }

    private static async Task<string> GetText(string url, string? apiKey = null, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd(UA);
        req.Headers.Accept.ParseAdd("application/json");
        if (!string.IsNullOrEmpty(apiKey)) req.Headers.Add("apikey", apiKey);
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    // ---------- 线路 1：3DM ----------
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };
    private static async Task<ModFetchResult> Fetch3dm(int page, string keyword, CancellationToken ct)
    {
        var body = new { page, pageSize = 24, gameId = new[] { 497 }, order = 1, search = keyword };
        var json = JsonSerializer.Serialize(body);
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://mod.3dmgame.com/api/search/getModlist")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.UserAgent.ParseAdd(UA);
        using var resp = await Http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        if (!root.GetProperty("success").GetBoolean()) return Fail(root.TryGetProperty("msg", out var m) ? m.GetString() ?? "失败" : "失败");
        var data = root.GetProperty("data");
        int count = data.GetProperty("count").GetInt32();
        var cards = new List<ModCardItem>();
        foreach (var m in data.GetProperty("mods").EnumerateArray())
        {
            string img = GetStr(m, "mods_image_url");
            if (!string.IsNullOrEmpty(img) && !img.StartsWith("http", StringComparison.OrdinalIgnoreCase))
                img = "https://assets-mod.3dmgame.com" + img;
            string id = GetIntStr(m, "id");
            cards.Add(new ModCardItem
            {
                Name = GetStr(m, "mods_title"),
                ImageUrl = img,
                Summary = GetStr(m, "mods_desc"),
                Author = GetStr(m, "user_nickName"),
                Downloads = GetLong(m, "mods_download_cnt"),
                DetailUrl = string.IsNullOrEmpty(id) ? "" : "https://mod.3dmgame.com/mod/" + id,
                Source = ModSource.ThreeDM,
                Id = id
            });
        }
        return new ModFetchResult { Ok = true, Cards = cards, HasMore = page * 24 < count };
    }

    // ---------- 线路 2：Nexus（v3 /mods/search，POST；旧的 v1 mods.json 已废弃返回 404）----------
    private static async Task<ModFetchResult> FetchNexus(int page, string keyword, string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key))
            return new ModFetchResult { Ok = false, Message = "Nexus 线路需要先在设置里填写 API Key" };

        // v3 规范：POST https://api.nexusmods.com/v3/mods/search
        // body { filters:{games:["slaythespire2"]}, query?, sort:{field,direction},
        //        pagination:{type:"page", page, page_size} }
        var body = new
        {
            filters = new { games = new[] { "slaythespire2" } },
            query = keyword.Length >= 2 ? keyword : null,
            sort = new { field = "downloads", direction = "desc" },
            pagination = new { type = "page", page, page_size = 24 }
        };
        var json = JsonSerializer.Serialize(body, new JsonSerializerOptions
        {
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.nexusmods.com/v3/mods/search")
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };
        req.Headers.UserAgent.ParseAdd(UA);
        req.Headers.Accept.ParseAdd("application/json");
        req.Headers.Add("apikey", key.Trim());
        using var resp = await Http.SendAsync(req, ct);
        if ((int)resp.StatusCode == 401) return Fail("API Key 无效，请在设置里重新填写");
        if ((int)resp.StatusCode == 422) return Fail("搜索关键词太短（至少 2 个字符）或参数无效");
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var data = root.GetProperty("data");
        var meta = root.TryGetProperty("meta", out var mt) ? mt : default;

        int totalCount = 0;
        if (meta.ValueKind == JsonValueKind.Object && meta.TryGetProperty("total_count", out var tc))
            totalCount = tc.GetInt32();

        var cards = new List<ModCardItem>();
        foreach (var m in data.GetProperty("mods").EnumerateArray())
        {
            string id = GetStr(m, "game_scoped_id");
            string img = GetStr(m, "thumbnail_url");
            string author = "";
            if (m.TryGetProperty("author", out var au) && au.ValueKind == JsonValueKind.Object)
                author = GetStr(au, "name");
            cards.Add(new ModCardItem
            {
                Name = GetStr(m, "name"),
                ImageUrl = img,
                Summary = GetStr(m, "summary"),
                Author = author,
                Downloads = GetLong(m, "downloads"),
                DetailUrl = string.IsNullOrEmpty(id) ? "" : "https://www.nexusmods.com/slaythespire2/mods/" + id,
                Source = ModSource.Nexus,
                Id = id
            });
        }
        bool hasMore = totalCount > 0 ? page * 24 < totalCount : cards.Count >= 24;
        return new ModFetchResult { Ok = true, Cards = cards, HasMore = hasMore };
    }

    // ---------- 线路 3：尖塔补给站 ----------
    /// <summary>读一个补给站条目的内容版本（检查更新用）。失败返回 Ok=false，不抛异常。</summary>
    public static async Task<SiteItemInfo> FetchApricityItemAsync(string id, CancellationToken ct = default)
    {
        var info = new SiteItemInfo();
        if (string.IsNullOrWhiteSpace(id)) return info;
        try
        {
            using var doc = JsonDocument.Parse(await GetText(
                $"https://workshop.apricityx.top/api/workshop/item?appId=2868840&publishedFileId={id}", null, ct));
            var m = doc.RootElement;
            info.Title = GetStr(m, "title");
            info.ContentVersion = GetStr(m, "contentVersion");
            info.UpdatedAt = GetStr(m, "updatedAt");
            info.DetailUrl = GetStr(m, "workshopUrl");
            info.FileSizeBytes = GetLong(m, "fileSizeBytes");
            if (DateTime.TryParse(info.UpdatedAt, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal |
                    System.Globalization.DateTimeStyles.AssumeUniversal, out var t))
                info.UpdatedAtUtc = t;
            info.Ok = !string.IsNullOrWhiteSpace(info.ContentVersion)
                   || !string.IsNullOrWhiteSpace(info.UpdatedAt);
            return info;
        }
        catch (Exception ex)
        {
            Log.Write($"读取尖塔补给站条目 {id} 失败: {ex.Message}");
            return info;
        }
    }

    private static async Task<ModFetchResult> FetchApricity(int page, string keyword, CancellationToken ct)
    {
        var url = $"https://workshop.apricityx.top/api/workshop/mods?appId=2868840&page={page}&pageSize=24&sort=subscriptions"
                + (string.IsNullOrEmpty(keyword) ? "" : "&query=" + Uri.EscapeDataString(keyword));
        using var doc = JsonDocument.Parse(await GetText(url, null, ct));
        var root = doc.RootElement;
        int totalPages = 0;
        if (root.TryGetProperty("totalPages", out var tp)) totalPages = tp.GetInt32();
        var cards = new List<ModCardItem>();
        foreach (var m in root.GetProperty("items").EnumerateArray())
        {
            string img = GetStr(m, "previewUrl");
            if (!string.IsNullOrEmpty(img) && img.StartsWith("/"))
                img = "https://workshop.apricityx.top" + img;
            string fid = GetStr(m, "publishedFileId");
            cards.Add(new ModCardItem
            {
                Name = GetStr(m, "title"),
                ImageUrl = img,
                Summary = GetStr(m, "description"),
                Author = GetStr(m, "creatorSteamId"),
                Downloads = GetLong(m, "subscriptions"),
                DetailUrl = $"https://steamcommunity.com/sharedfiles/filedetails/?id={fid}",
                Source = ModSource.Apricity,
                Id = fid
            });
        }
        return new ModFetchResult { Ok = true, Cards = cards, HasMore = page < totalPages };
    }

    // ---------- 线路 4：玩家动力（游标分页）----------
    private static async Task<ModFetchResult> FetchWanJia(int page, string keyword, CancellationToken ct)
    {
        var key = (keyword ?? "").Trim();
        var cacheKey = key.ToLowerInvariant();
        if (!WanJiaMarkers.TryGetValue(cacheKey, out var markers))
        {
            markers = new Dictionary<int, string> { [1] = "" };
            WanJiaMarkers[cacheKey] = markers;
        }
        string marker = markers.TryGetValue(page, out var mk) ? mk : "";
        var url = $"https://api.wanjiadongli.com/www/games/33708/mods?gameId=33708&size=18"
                + (string.IsNullOrEmpty(key) ? "" : "&keyword=" + Uri.EscapeDataString(key))
                + (string.IsNullOrEmpty(marker) ? "" : "&marker=" + Uri.EscapeDataString(marker));
        using var doc = JsonDocument.Parse(await GetText(url, null, ct));
        var root = doc.RootElement;
        if (root.GetProperty("code").GetInt32() != 200) return Fail("玩家动力接口返回异常");
        var result = root.GetProperty("result");
        bool hasNext = result.GetProperty("hasNext").GetBoolean();
        string nextMarker = result.TryGetProperty("marker", out var mk2) ? mk2.GetString() ?? "" : "";
        if (hasNext && !string.IsNullOrEmpty(nextMarker)) markers[page + 1] = nextMarker;

        var cards = new List<ModCardItem>();
        foreach (var m in result.GetProperty("data").EnumerateArray())
        {
            string id = GetIntStr(m, "id");
            cards.Add(new ModCardItem
            {
                Name = GetStr(m, "name"),
                ImageUrl = GetStr(m, "cover"),
                Summary = "",
                Author = "",
                Downloads = GetLong(m, "storageCount"),
                DetailUrl = string.IsNullOrEmpty(id) ? "" : $"https://www.wanjiadongli.com/mods/{id}",
                Source = ModSource.WanJia,
                Id = id
            });
        }
        return new ModFetchResult { Ok = true, Cards = cards, HasMore = hasNext };
    }

    // ---------- 下载：拿到压缩包存到临时文件，供 ImportService 安装 ----------
    /// <summary>
    /// 下载指定 Mod 到临时文件。
    /// 3DM 走直链；尖塔补给站走内置 Steam Workshop 协议（无需扩展）；
    /// Nexus（免费 key）与玩家动力无下载权限，返回 NeedBrowser 让 UI 兜底跳原站。
    /// </summary>
    public static async Task<ModDownloadResult> DownloadAsync(
        ModCardItem card, string nexusKey, IProgress<string>? progress = null,
        CancellationToken ct = default, string nexusLink = "")
    {
        // Nexus：用网页签发的 nxm 下载凭证换取 CDN 直链（免费用户的唯一程序下载途径）
        if (card.Source == ModSource.Nexus)
        {
            var cred = NexusDownloadService.Parse(nexusLink);
            var nx = await NexusDownloadService.DownloadAsync(cred, nexusKey, progress, ct, card.Id);
            if (nx.Ok)
                return new ModDownloadResult
                {
                    Ok = true, FilePath = nx.FilePath,
                    FileName = SanitizeFileName(card.Name) + ".zip",
                    Message = nx.Message
                };
            return new ModDownloadResult { Ok = false, NeedBrowser = true, Message = nx.Message };
        }

        // 尖塔补给站：内置 C# Steam depot 下载（descriptor→manifest→chunk 解密→打包）
        if (card.Source == ModSource.Apricity)
        {
            var ws = await SteamWorkshopDownloadService.DownloadAsync(card.Id, card.Name, progress, ct);
            if (ws.Ok)
                return new ModDownloadResult
                {
                    Ok = true, FilePath = ws.FilePath,
                    FileName = SanitizeFileName(card.Name) + ".zip",
                    Message = ws.Message
                };
            return new ModDownloadResult
            {
                Ok = false, NeedBrowser = true, Message = ws.Message, SiteDown = ws.SiteDown
            };
        }

        try
        {
            string? url = null;
            try
            {
                url = card.Source switch
                {
                    ModSource.ThreeDM => await Get3dmDownloadUrl(card.Id, ct),
                    ModSource.Nexus => null,   // 免费 key 无法拿签名下载链接
                    ModSource.Apricity => await GetApricityDownloadUrl(card.Id, ct),
                    ModSource.WanJia => null,  // 无公开下载接口
                    _ => null
                };
            }
            catch (Exception ex)
            {
                Log.Write($"解析 {SourceName(card.Source)} 下载地址失败: {ex.Message}");
                // 非 3DM 线路：拿不到下载地址也走浏览器兜底，不让用户卡在一条报错上
                if (card.Source != ModSource.ThreeDM) return NeedBrowserResult(card.Source);
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                if (card.Source == ModSource.ThreeDM)
                    return new ModDownloadResult { Ok = false, Message = "没找到这个 Mod 的直链，请到原站下载。" };
                return NeedBrowserResult(card.Source);
            }

            progress?.Report("正在下载压缩包…");
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd(UA);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            string ext = InferExt(resp.Content.Headers.ContentType?.MediaType, url);
            string fileName = SanitizeFileName(card.Name) + ext;
            string tempDir = Path.Combine(Path.GetTempPath(), "sts2launcher_downloads");
            Directory.CreateDirectory(tempDir);
            // 临时文件名带上 Mod 名：导入时目录名就是从这里来的，
            // 以前用 GUID 命名，装完 mods 里就是一串哈希（看着像乱码）。
            string path = Path.Combine(tempDir,
                SanitizeFileName(card.Name) + "_" + Guid.NewGuid().ToString("N")[..6] + ext);

            long total = resp.Content.Headers.ContentLength ?? 0;
            long written = 0;
            await using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            {
                var buf = new byte[81920];
                int read;
                while ((read = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, read), ct);
                    written += read;
                    if (total > 0 && written % (2 * 1024 * 1024) < buf.Length)
                        progress?.Report($"已下载 {written / 1024 / 1024} / {total / 1024 / 1024} MB…");
                }
            }
            return new ModDownloadResult
            {
                Ok = true, FilePath = path, FileName = fileName, SizeBytes = written,
                Message = $"已下载 {fileName}（{SizeText(written)}）"
            };
        }
        catch (OperationCanceledException) { return new ModDownloadResult { Ok = false, Message = "已取消下载" }; }
        catch (Exception ex)
        {
            Log.Write($"下载 {SourceName(card.Source)} 失败: {ex.Message}");
            return new ModDownloadResult { Ok = false, Message = "下载失败：" + ex.Message };
        }
    }

    private static ModDownloadResult NeedBrowserResult(ModSource source)
    {
        var reason = source switch
        {
            ModSource.Nexus => "Nexus 的 Mod 下载需要 Premium 会员或在网页登录生成下载凭据，启动器无法代下。",
            ModSource.Apricity => "尖塔补给站的条目来自 Steam 创意工坊，需要 Steam 授权或浏览器扩展下载，启动器无法代下。",
            ModSource.WanJia => "玩家动力没有开放的下载接口，需要在原站或官方客户端下载。",
            _ => "该线路暂不支持直接下载。"
        };
        return new ModDownloadResult { Ok = false, NeedBrowser = true, Message = reason + "已为你打开原站页面。" };
    }

    /// <summary>3DM：详情里 mods_resource 的第一个直链（资源 URL，非 Download2 跳转）。</summary>
    private static async Task<string?> Get3dmDownloadUrl(string id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        using var doc = JsonDocument.Parse(await GetText("https://mod.3dmgame.com/api/mods/" + id, null, ct));
        var root = doc.RootElement;
        if (!root.TryGetProperty("success", out var ok) || !ok.GetBoolean()) return null;
        var data = root.GetProperty("data");
        if (data.TryGetProperty("mods_resource", out var res) && res.ValueKind == JsonValueKind.Array)
            foreach (var r in res.EnumerateArray())
            {
                string u = GetStr(r, "mods_resource_url");
                if (u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return u;
            }
        return null;
    }

    /// <summary>尖塔补给站：仅 descriptor 返回 mode=DIRECT 且有 directUrl 时可直下；UGC 返回 null 需浏览器。</summary>
    private static async Task<string?> GetApricityDownloadUrl(string id, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        using var doc = JsonDocument.Parse(await GetText(
            $"https://workshop.apricityx.top/api/downloads/browser/descriptor?appId=2868840&publishedFileId={id}",
            null, ct));
        var root = doc.RootElement;
        string mode = GetStr(root, "mode");
        string direct = GetStr(root, "directUrl");
        return mode.Equals("DIRECT", StringComparison.OrdinalIgnoreCase) && direct.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? direct : null;
    }

    private static string InferExt(string? mediaType, string url)
    {
        var m = (mediaType ?? "").ToLowerInvariant();
        if (m.Contains("zip")) return ".zip";
        if (m.Contains("7z") || m.Contains("x-7z")) return ".7z";
        if (m.Contains("rar")) return ".rar";
        var lower = url.ToLowerInvariant();
        foreach (var ext in new[] { ".zip", ".7z", ".rar" })
            if (lower.Contains(ext)) return ext;
        return ".zip"; // 默认当 zip，ImportService 会按实际格式处理
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var s = new string((name ?? "mod").Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(s) ? "mod" : s.Length > 60 ? s[..60] : s;
    }

    private static string SizeText(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / 1024.0 / 1024.0:F1} MB" : $"{bytes / 1024.0:F0} KB";

    // ---------- 详情：四条线路各自的详情接口，失败时用卡片信息兜底 ----------
    public static async Task<ModDetail> FetchDetailAsync(ModCardItem card, string nexusKey, CancellationToken ct = default)
    {
        // 先用卡片信息做兜底，详情接口失败也能显示基本内容
        var d = new ModDetail
        {
            Name = card.Name, ImageUrl = card.ImageUrl, Author = card.Author,
            Description = card.Summary, Downloads = card.Downloads,
            DetailUrl = card.DetailUrl, Source = card.Source
        };
        try
        {
            return card.Source switch
            {
                ModSource.ThreeDM => await Detail3dm(card, d, ct),
                ModSource.Nexus => await DetailNexus(card, d, nexusKey, ct),
                ModSource.Apricity => await DetailApricity(card, d, ct),
                ModSource.WanJia => await DetailWanJia(card, d, ct),
                _ => d
            };
        }
        catch (Exception ex)
        {
            Log.Write($"读取 {SourceName(card.Source)} 详情失败（用列表信息展示）: {ex.Message}");
            return d;
        }
    }

    private static async Task<ModDetail> Detail3dm(ModCardItem card, ModDetail d, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(card.Id)) return d;
        using var doc = JsonDocument.Parse(await GetText("https://mod.3dmgame.com/api/mods/" + card.Id, null, ct));
        var root = doc.RootElement;
        if (!root.TryGetProperty("success", out var ok) || !ok.GetBoolean()) return d;
        var m = root.GetProperty("data");
        d.Name = GetStr(m, "mods_title");
        d.Author = GetStr(m, "mods_author");
        d.Version = GetStr(m, "mods_version");
        d.Type = GetStr(m, "mods_type_name");
        d.Summary = GetStr(m, "mods_desc");
        d.Description = CleanText(GetStr(m, "mods_content"));
        if (string.IsNullOrEmpty(d.Description)) d.Description = d.Summary;
        d.Downloads = GetLong(m, "mods_download_cnt");
        d.UpdatedText = FormatTime(GetStr(m, "mods_updateTime"));
        string img = GetStr(m, "mods_image_url");
        if (!string.IsNullOrEmpty(img) && !img.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            img = "https://assets-mod.3dmgame.com" + img;
        if (!string.IsNullOrEmpty(img)) d.ImageUrl = img;
        if (m.TryGetProperty("mods_images_url", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
            foreach (var im in imgs.EnumerateArray())
            {
                string u = im.GetString() ?? "";
                if (string.IsNullOrEmpty(u)) continue;
                if (!u.StartsWith("http", StringComparison.OrdinalIgnoreCase)) u = "https://assets-mod.3dmgame.com/static/upload/" + u;
                d.Gallery.Add(u);
            }
        return d;
    }

    private static async Task<ModDetail> DetailNexus(ModCardItem card, ModDetail d, string key, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(card.Id)) return d;
        using var doc = JsonDocument.Parse(await GetText(
            $"https://api.nexusmods.com/v3/games/slaythespire2/mods/{card.Id}", key, ct));
        var m = doc.RootElement.TryGetProperty("data", out var dd) ? dd : doc.RootElement;
        d.Name = GetStr(m, "name");
        d.Author = GetStr(m, "author");
        d.Version = GetStr(m, "version");
        d.Description = CleanText(GetStr(m, "description"));
        d.Summary = d.Description.Length > 0 ? d.Description.Split('\n')[0] : "";
        if (m.TryGetProperty("stats", out var st) && st.ValueKind == JsonValueKind.Object)
            d.Downloads = GetLong(st, "downloads");
        if (m.TryGetProperty("category", out var cat) && cat.ValueKind == JsonValueKind.Object)
            d.Type = GetStr(cat, "name");
        if (m.TryGetProperty("primary_image", out var pi) && pi.ValueKind == JsonValueKind.Object)
        {
            string u = GetStr(pi, "url");
            if (!string.IsNullOrEmpty(u)) d.ImageUrl = u;
        }
        if (m.TryGetProperty("gallery_images", out var g) && g.ValueKind == JsonValueKind.Array)
            foreach (var im in g.EnumerateArray())
                if (im.ValueKind == JsonValueKind.Object)
                {
                    string u = GetStr(im, "url");
                    if (!string.IsNullOrEmpty(u)) d.Gallery.Add(u);
                }
        return d;
    }

    private static async Task<ModDetail> DetailApricity(ModCardItem card, ModDetail d, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(card.Id)) return d;
        using var doc = JsonDocument.Parse(await GetText(
            $"https://workshop.apricityx.top/api/workshop/item?appId=2868840&publishedFileId={card.Id}", null, ct));
        var m = doc.RootElement;
        d.Name = GetStr(m, "title");
        d.Description = CleanText(GetStr(m, "description"));
        d.Summary = d.Description.Length > 0 ? d.Description.Split('\n')[0] : "";
        d.UpdatedText = FormatTime(GetStr(m, "updatedAt"));
        d.Downloads = card.Downloads; // item 接口无订阅数，沿用列表值
        d.DetailUrl = GetStr(m, "workshopUrl");
        string img = GetStr(m, "previewUrl");
        if (!string.IsNullOrEmpty(img) && img.StartsWith("/")) img = "https://workshop.apricityx.top" + img;
        if (!string.IsNullOrEmpty(img)) d.ImageUrl = img;
        if (m.TryGetProperty("imageUrls", out var imgs) && imgs.ValueKind == JsonValueKind.Array)
            foreach (var im in imgs.EnumerateArray())
            {
                string u = im.GetString() ?? "";
                if (!string.IsNullOrEmpty(u) && u.StartsWith("/")) u = "https://workshop.apricityx.top" + u;
                if (!string.IsNullOrEmpty(u)) d.Gallery.Add(u);
            }
        return d;
    }

    private static async Task<ModDetail> DetailWanJia(ModCardItem card, ModDetail d, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(card.Id)) return d;
        using var doc = JsonDocument.Parse(await GetText(
            $"https://api.wanjiadongli.com/www/mods/{card.Id}", null, ct));
        var root = doc.RootElement;
        if (!root.TryGetProperty("result", out var m) || m.ValueKind != JsonValueKind.Object) return d;
        d.Name = GetStr(m, "name");
        d.Description = CleanText(GetStr(m, "content"));
        string instruction = CleanText(GetStr(m, "instruction"));
        if (!string.IsNullOrEmpty(instruction)) d.Description += (d.Description.Length > 0 ? "\n\n" : "") + "安装说明：" + instruction;
        d.Summary = d.Description.Length > 0 ? d.Description.Split('\n')[0] : "";
        d.Downloads = GetLong(m, "storageCount");
        d.UpdatedText = FormatUnix(GetLong(m, "updatedTime"));
        string img = GetStr(m, "cover");
        if (!string.IsNullOrEmpty(img)) d.ImageUrl = img;
        if (m.TryGetProperty("author", out var au) && au.ValueKind == JsonValueKind.Object)
            d.Author = GetStr(au, "nickname");
        if (m.TryGetProperty("mainVersion", out var mv) && mv.ValueKind == JsonValueKind.Object)
            d.Version = GetStr(mv, "name");
        return d;
    }

    /// <summary>把 HTML / BBCode / URL 标签清洗成可读纯文本，避免详情里出现标记。</summary>
    public static string CleanText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var s = raw.Replace("\r\n", "\n").Replace("\r", "\n");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<br\s*/?>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</p>|</div>|</li>", "\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\[/?[a-zA-Z][^\]]*\]", ""); // BBCode 标签
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<[^>]+>", ""); // 剩余 HTML 标签
        s = System.Net.WebUtility.HtmlDecode(s);
        var lines = s.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0);
        return string.Join("\n", lines);
    }

    private static string FormatTime(string iso)
        => DateTime.TryParse(iso, out var dt) ? dt.ToLocalTime().ToString("yyyy-MM-dd") : "";

    private static string FormatUnix(long sec)
        => sec > 0 ? DateTimeOffset.FromUnixTimeSeconds(sec).LocalDateTime.ToString("yyyy-MM-dd") : "";

    // ----- JSON 取值帮助（字段缺失不炸）-----
    private static string GetStr(JsonElement o, string name)
        => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";
    private static long GetLong(JsonElement o, string name)
        => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v)
           && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;
    private static string GetIntStr(JsonElement o, string name)
        => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v)
           ? v.ValueKind switch
           {
               JsonValueKind.Number => v.GetRawText(),
               JsonValueKind.String => v.GetString() ?? "",
               _ => ""
           } : "";
}
