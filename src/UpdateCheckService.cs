using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>检查更新时命中的站点。</summary>
public enum UpdateSite { None, Supply, Nexus }

/// <summary>一次「检查更新」的结果。UI 只读它，不自己再算版本。</summary>
public sealed class UpdateCheckResult
{
    /// <summary>查询流程是否走通（不代表一定有新版本）。</summary>
    public bool Ok { get; set; }

    /// <summary>是否在站点上找到了这个 Mod。</summary>
    public bool Found { get; set; }

    public UpdateSite Site { get; set; }

    public string SiteName => Site switch
    {
        UpdateSite.Supply => "尖塔补给站",
        UpdateSite.Nexus => "Nexus Mods",
        _ => ""
    };

    /// <summary>给用户看的说明（没找到、缺 Key、网络失败等）。</summary>
    public string Message { get; set; } = "";

    public string LocalVersion { get; set; } = "";

    /// <summary>被检查的 Mod 显示名（弹窗标题用）。</summary>
    public string ModName { get; set; } = "";

    /// <summary>站点版本的可读文本（补给站是更新日期，Nexus 是版本号）。</summary>
    public string RemoteVersion { get; set; } = "";

    /// <summary>弹窗里这一行的标题：补给站没有版本号，标「站点更新」更诚实。</summary>
    public string RemoteLabel { get; set; } = "站点版本";

    /// <summary>用于比对的原始值（补给站 contentVersion / Nexus version）。</summary>
    public string RemoteVersionRaw { get; set; } = "";

    public bool HasUpdate { get; set; }

    /// <summary>站点信息不足以判断（例如本地没有版本号、站点也没有更新时间）。</summary>
    public bool Undetermined { get; set; }

    public DateTime? SiteUpdatedAt { get; set; }

    public string ContentVersion { get; set; } = "";

    /// <summary>命中的站点条目，下载时直接用它，不用再搜一遍。</summary>
    public ModCardItem? Card { get; set; }

    public string DetailUrl { get; set; } = "";

    /// <summary>比对依据的说明，显示在弹窗里，避免用户以为「版本号」是站点给的。</summary>
    public string SiteNote { get; set; } = "";

    public string LocalVersionText => string.IsNullOrWhiteSpace(LocalVersion) ? "清单未写版本" : LocalVersion;

    public string RemoteVersionText => string.IsNullOrWhiteSpace(RemoteVersion) ? "未知" : RemoteVersion;
}

/// <summary>
/// 检查 Mod 更新：先搜尖塔补给站，搜不到再搜 Nexus，然后拿站点版本与本地比对。
/// 只做查询与判断，不碰 UI、不下载；下载由调用方拿 <see cref="UpdateCheckResult.Card"/> 去走既有下载流程。
/// </summary>
public static class UpdateCheckService
{
    /// <summary>
    /// 版本号解析：取开头的数字段，遇到字母等非版本字符就停。
    /// "v1.2.3" / "1.2.3.0" / "1.2.3-beta" 都能解析成 [1,2,3(,0)]。
    /// 解析不出任何数字返回 null。
    /// </summary>
    public static List<int>? ParseVersion(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var text = s!.Trim();
        if (text.Length > 0 && (text[0] == 'v' || text[0] == 'V')) text = text.Substring(1);

        var parts = new List<int>();
        var sb = new StringBuilder();
        foreach (char ch in text)
        {
            if (char.IsDigit(ch)) { sb.Append(ch); continue; }
            if (ch == '.' || ch == '-' || ch == '_' || ch == '+')
            {
                if (sb.Length > 0) { parts.Add(ToInt(sb.ToString())); sb.Clear(); }
                continue;
            }
            break; // 出现其它字符（字母、空格、中文）就不再往后取
        }
        if (sb.Length > 0) parts.Add(ToInt(sb.ToString()));
        return parts.Count > 0 ? parts : null;
    }

    private static int ToInt(string digits)
    {
        // 超长数字段（时间戳之类）截断，避免溢出
        if (digits.Length > 9) digits = digits.Substring(0, 9);
        return int.TryParse(digits, out var v) ? v : 0;
    }

    /// <summary>
    /// 比较两个版本号：1=左新，0=相同，-1=右新；任一侧解析不出返回 null。
    /// 缺的段按 0 补（1.2 与 1.2.0 视为相同）。
    /// </summary>
    public static int? CompareVersions(string? a, string? b)
    {
        var pa = ParseVersion(a);
        var pb = ParseVersion(b);
        if (pa == null || pb == null) return null;
        int n = Math.Max(pa.Count, pb.Count);
        for (int i = 0; i < n; i++)
        {
            int x = i < pa.Count ? pa[i] : 0;
            int y = i < pb.Count ? pb[i] : 0;
            if (x != y) return x > y ? 1 : -1;
        }
        return 0;
    }

    /// <summary>
    /// 给搜索结果打分，选最像本地这个 Mod 的那张卡片。
    /// 完全同名给最高分；互相包含按长度差扣分；都不沾返回 0（不采用）。
    /// </summary>
    internal static int MatchScore(string cardName, IEnumerable<string> targets)
    {
        string n = InstalledNameMatcher.Normalize(cardName);
        if (n.Length < 3) return 0;
        int best = 0;
        foreach (var t in targets)
        {
            string x = InstalledNameMatcher.Normalize(t);
            if (x.Length < 3) continue;
            if (n == x) return 1000 + Math.Min(n.Length, 30);
            // 包含关系容易误配（「Lib」会被「BaseLib」包含），两边都至少 4 个字符才认
            if (Math.Min(n.Length, x.Length) >= 4 && (n.Contains(x) || x.Contains(n)))
                best = Math.Max(best, 500 - Math.Abs(n.Length - x.Length));
        }
        return best;
    }

    internal static ModCardItem? PickCard(IEnumerable<string> targets, IEnumerable<ModCardItem> cards)
    {
        var list = targets.ToList();
        ModCardItem? best = null;
        int bestScore = 0;
        foreach (var c in cards)
        {
            int s = MatchScore(c.Name, list);
            if (s > bestScore) { bestScore = s; best = c; }
        }
        return best;
    }

    private static async Task<ModCardItem?> SearchAsync(
        ModSource source, List<string> queries, string nexusKey, CancellationToken ct)
    {
        foreach (var q in queries)
        {
            var r = await ModDownloadService.FetchAsync(source, 1, q, nexusKey, ct);
            if (!r.Ok || r.Cards.Count == 0) continue;
            var pick = PickCard(queries, r.Cards);
            if (pick != null) return pick;
        }
        return null;
    }

    /// <summary>
    /// 检查一个 Mod 有没有更新。
    /// storedContentVersion：上次从这里装/更新时记下的站点内容版本（可为空）。
    /// </summary>
    public static async Task<UpdateCheckResult> CheckAsync(
        ModItem mod, string nexusKey, string storedContentVersion, CancellationToken ct = default)
    {
        var r = new UpdateCheckResult { LocalVersion = mod.Version ?? "", ModName = mod.NameText };
        var queries = new[] { mod.DisplayName, mod.NameText, mod.ModId }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        try
        {
            // ---------- 1. 尖塔补给站 ----------
            var card = await SearchAsync(ModSource.Apricity, queries, "", ct);
            if (card != null)
            {
                var item = await ModDownloadService.FetchApricityItemAsync(card.Id, ct);
                r.Ok = true;
                r.Found = true;
                r.Site = UpdateSite.Supply;
                r.Card = card;
                r.ContentVersion = item.ContentVersion;
                r.RemoteVersionRaw = item.ContentVersion;
                r.SiteUpdatedAt = item.UpdatedAtUtc;
                r.DetailUrl = item.DetailUrl.Length > 0 ? item.DetailUrl : card.DetailUrl;
                r.RemoteVersion = item.UpdatedAtUtc.HasValue
                    ? item.UpdatedAtUtc.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : "未知";
                r.RemoteLabel = "站点更新";

                if (!string.IsNullOrEmpty(storedContentVersion) && !string.IsNullOrEmpty(item.ContentVersion))
                {
                    // 有记录：内容版本一模一样就是最新，变了就是站点换过内容（最准确）
                    r.HasUpdate = !string.Equals(storedContentVersion, item.ContentVersion, StringComparison.Ordinal);
                    r.SiteNote = "按站点内容版本比对（本机记录 " + ShortContentVersion(storedContentVersion) + "）";
                }
                else if (item.UpdatedAtUtc.HasValue && mod.InstalledAt > DateTime.MinValue)
                {
                    // 没记录（手动导入 / 旧版本装的）：比「站点更新时间」和「本地安装时间」。
                    // 留 24 小时容差：压缩包里清单保留的是原始时间戳，同一天内差几小时很常见，
                    // 不设容差会把「同一天装的同一个版本」误报成有更新。
                    r.HasUpdate = item.UpdatedAtUtc.Value.ToLocalTime() > mod.InstalledAt.AddHours(24);
                    r.SiteNote = $"站点没有版本号，按更新时间比对（本地装于 {mod.InstalledAt:yyyy-MM-dd}）";
                }
                else
                {
                    r.Undetermined = true;
                    r.SiteNote = "站点与本地都缺时间信息，无法判断";
                }
                return r;
            }

            // ---------- 2. Nexus ----------
            if (string.IsNullOrWhiteSpace(nexusKey))
            {
                r.Ok = true;
                r.Found = false;
                r.Message = "尖塔补给站没有找到这个 Mod；Nexus 线路需要先在「设置 → 通用」填 API Key。";
                return r;
            }

            var ncard = await SearchAsync(ModSource.Nexus, queries, nexusKey, ct);
            if (ncard == null)
            {
                r.Ok = true;
                r.Found = false;
                r.Message = "尖塔补给站和 Nexus 都没有找到这个 Mod。";
                return r;
            }

            var detail = await ModDownloadService.FetchDetailAsync(ncard, nexusKey, ct);
            r.Ok = true;
            r.Found = true;
            r.Site = UpdateSite.Nexus;
            r.Card = ncard;
            r.RemoteVersion = detail.Version;
            r.RemoteVersionRaw = detail.Version;
            r.DetailUrl = detail.DetailUrl;
            r.SiteNote = "按 Nexus 上的版本号比对";

            var cmp = CompareVersions(detail.Version, mod.Version);
            if (cmp == null) r.Undetermined = true;
            else r.HasUpdate = cmp > 0;
            return r;
        }
        catch (OperationCanceledException)
        {
            return new UpdateCheckResult { Ok = false, Message = "已取消" };
        }
        catch (Exception ex)
        {
            Log.Write($"检查更新失败（{mod.DirName}）: {ex.Message}");
            return new UpdateCheckResult { Ok = false, Message = "检查失败：" + ex.Message };
        }
    }

    /// <summary>contentVersion 形如 v1795977127-dfe7dee3…，只取前半段给用户看，太长没必要。</summary>
    private static string ShortContentVersion(string v)
    {
        int dash = v.IndexOf('-');
        var head = dash > 0 ? v.Substring(0, dash) : v;
        return head.Length > 14 ? head.Substring(0, 14) + "…" : head;
    }
}
