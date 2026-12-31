using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// 用隐藏的 WebView2 浏览器处理 Nexus 登录与下载凭证。
/// WebView2 是真实 Chromium，能通过 Nexus 的 Cloudflare 挑战（纯 HttpClient 做不到），
/// 且登录态持久化在 UserDataFolder，登录一次后续后台复用。
/// 登录需真人交互，故由设置页「登录 Nexus」按钮打开可见窗口完成；下载凭证在后台浏览器里用登录态换取。
/// </summary>
public static class NexusBrowserService
{
    private const string SiteBase = "https://www.nexusmods.com";
    private const int GameId = 8916; // slaythespire2
    private const string GameDomain = "slaythespire2";

    /// <summary>持久化目录：存 cookie / cf_clearance，登录一次后长期复用。</summary>
    private static string UserDataFolder => Path.Combine(Paths.Root, "launcher_tools", "nexus_webview");

    private static CoreWebView2Environment? _env;

    private static async Task<CoreWebView2Environment> GetEnv()
    {
        if (_env == null)
        {
            Directory.CreateDirectory(UserDataFolder);
            _env = await CoreWebView2Environment.CreateAsync(userDataFolder: UserDataFolder);
        }
        return _env;
    }

    /// <summary>
    /// 是否已登录：快路径，只看持久化标记是否存在且没过期。
    /// 标记只会在登录窗里通过严格判定后才写入；网页端退出后启动器无法感知，
    /// 设置页提供「清除登录状态」按钮手动清除。
    /// </summary>
    public static bool IsLoggedIn()
    {
        try
        {
            var marker = Path.Combine(UserDataFolder, "login.marker");
            if (!File.Exists(marker)) return false;
            // 超过 7 天没复核过就不再当作已登录
            return DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < TimeSpan.FromDays(7);
        }
        catch { return false; }
    }

    /// <summary>
    /// 登录态判定脚本：只认「Log Out / Sign Out」这种登录后才出现的标志。
    ///
    /// 旧规则有两个大坑（实测游客页也会命中）：
    /// ① cookie 名含 session/user/nexus/auth 就算登录——Nexus 给游客也发 nexusmods_session；
    /// ② DOM 里 a[href*="/users/"]、[class*="avatar"]——游客页上的 Mod 作者链接和头像。
    /// 返回 logged_in / logged_out / unknown（页面没加载好时不动标记，避免误清）。
    /// </summary>
    private const string LoginDetectJs = @"(function(){
        if(!document.body || document.readyState!=='complete') return 'unknown';
        var text=document.body.innerText||'';
        var title=document.title||'';
        if(!/nexus\s*mods/i.test(title+' '+text)) return 'unknown';
        var links=document.querySelectorAll('a');
        for(var i=0;i<links.length;i++){
            var h=(links[i].getAttribute('href')||'').toLowerCase();
            if(h.indexOf('/logout')>=0) return 'logged_in';
        }
        if(/\bLog\s*Out\b|\bSign\s*Out\b/i.test(text)) return 'logged_in';
        if(/\bLog\s*In\b|\bSign\s*In\b/i.test(text)) return 'logged_out';
        return 'unknown';
    })()";

    /// <summary>解析 ExecuteScriptAsync 的返回值（字符串结果带引号）。</summary>
    internal static bool TryParseLoginState(string? scriptResult, out bool loggedIn)
    {
        loggedIn = false;
        var s = (scriptResult ?? "").Trim().Trim('"');
        if (s == "logged_in") { loggedIn = true; return true; }
        if (s == "logged_out") return true;
        return false;
    }

    private static void MarkLoggedIn()
    {
        try
        {
            Directory.CreateDirectory(UserDataFolder);
            File.WriteAllText(Path.Combine(UserDataFolder, "login.marker"),
                DateTime.UtcNow.ToString("O"));
        }
        catch { }
    }

    public static void MarkLoggedOut()
    {
        try
        {
            var marker = Path.Combine(UserDataFolder, "login.marker");
            if (File.Exists(marker)) File.Delete(marker);
        }
        catch { }
    }

    /// <summary>打开可见的登录窗口；检测到登录成功后自动关闭并保存登录态，也可手动关闭。</summary>
    public static async Task ShowLoginWindow(Window owner)
    {
        var env = await GetEnv();
        var wv = new WebView2();

        // 顶部提示条 + 浏览器：让用户明确知道登录成功后会自动关闭
        var tip = new System.Windows.Controls.TextBlock
        {
            Text = "请在下方登录 Nexus Mods（可能需要通过 Cloudflare 验证）。登录成功后本窗口会自动关闭。",
            FontSize = 12, TextWrapping = System.Windows.TextWrapping.Wrap,
            Margin = new System.Windows.Thickness(12, 8, 12, 8),
            Foreground = System.Windows.SystemColors.ControlTextBrush
        };
        var grid = new System.Windows.Controls.Grid();
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition { Height = System.Windows.GridLength.Auto });
        grid.RowDefinitions.Add(new System.Windows.Controls.RowDefinition());
        System.Windows.Controls.Grid.SetRow(tip, 0);
        System.Windows.Controls.Grid.SetRow(wv, 1);
        grid.Children.Add(tip);
        grid.Children.Add(wv);

        var win = new Window
        {
            Title = "登录 Nexus Mods",
            Width = 1024, Height = 720,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = owner,
            Content = grid
        };
        // 关键：必须先 Show 让控件树加载（拿到 HWND），否则 EnsureCoreWebView2Async 会挂起。
        var closed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        win.Closed += (s, e) => closed.TrySetResult(true);
        owner.IsEnabled = false;
        win.Show();
        try
        {
            await wv.EnsureCoreWebView2Async(env);
        }
        catch
        {
            owner.IsEnabled = true;
            win.Close();
            throw;
        }

        // 登录检测：Nexus 登录多是页面内 AJAX，不触发导航，所以必须定时轮询。
        // 双重判断：① 页面 DOM 用户标志 ② CookieManager 里的登录会话 cookie。
        async Task<bool> DetectLoginAsync()
        {
            try
            {
                var res = await wv.CoreWebView2.ExecuteScriptAsync(LoginDetectJs);
                if (TryParseLoginState(res, out bool ok)) return ok;
            }
            catch { }
            return false;
        }

        wv.CoreWebView2.Navigate(SiteBase + "/");

        // 后台轮询（用 task 不阻塞等待窗口关闭）；检测到登录就提示并自动关窗
        using var pollCts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 200 && !pollCts.IsCancellationRequested; i++) // 最多约 5 分钟
            {
                try { await Task.Delay(1500, pollCts.Token); } catch { break; }
                if (closed.Task.IsCompleted) break;
                bool ok = await await wv.Dispatcher.InvokeAsync(() => DetectLoginAsync());
                if (ok)
                {
                    MarkLoggedIn();
                    try
                    {
                        await wv.Dispatcher.InvokeAsync(() =>
                        {
                            tip.Text = "登录成功！正在关闭窗口…";
                            tip.Foreground = System.Windows.Media.Brushes.SeaGreen;
                        });
                        await Task.Delay(700);
                        await wv.Dispatcher.InvokeAsync(() => win.Close());
                    }
                    catch { }
                    break;
                }
            }
        });

        try
        {
            await closed.Task; // 等用户关闭登录窗（自动或手动）
        }
        finally
        {
            pollCts.Cancel();
            owner.IsEnabled = true;
        }
        // 关窗时兜底再检测一次（防轮询未赶上就关闭）
        _ = wv.Dispatcher.InvokeAsync(async () => { if (await DetectLoginAsync()) MarkLoggedIn(); });
    }

    /// <summary>
    /// 后台（隐藏）用登录态调 GenerateDownloadUrl 拿 nxm 链接。
    /// 返回 nxm:// 字符串；失败返回空并给出原因。
    /// </summary>
    public static async Task<(bool Ok, string NxmUrl, string Message)> GetDownloadUrlAsync(
        string modId, string fileScopedId, CancellationToken ct = default)
    {
        WebView2? wv = null;
        Window? hidden = null;
        try
        {
            if (!IsLoggedIn()) return (false, "", "尚未登录 Nexus，请先在设置里点「登录 Nexus」。");
            var env = await GetEnv();

            // 隐藏窗口承载 WebView2（离屏），低占用：用完即关
            wv = new WebView2();
            hidden = new Window
            {
                Width = 1, Height = 1, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -10000, Top = -10000,
                Content = wv
            };
            hidden.Show();
            hidden.Hide();
            await wv.EnsureCoreWebView2Async(env);

            // 先导航到站点建立同源上下文（带上登录 cookie）
            string referer = $"{SiteBase}/{GameDomain}/mods/{modId}?tab=files&file_id={fileScopedId}";
            wv.CoreWebView2.Navigate(referer);
            await WaitForNavigation(wv, 6000, ct);
            // 等关键：Cloudflare 挑战是 JS 渲染，URL 不变！必须等页面 DOM 真正加载完成
            // （标题不再是「请稍候/Just a moment」、body 有实质内容），否则 fetch 发在挑战页上下文，
            // 挑战完成后页面跳转会把 window.__nx 重置，表现为一直读到 {}。
            bool pageReady = false;
            for (int i = 0; i < 40; i++) // 最多 ~20 秒
            {
                await Task.Delay(500, ct);
                try
                {
                    var chk = await wv.CoreWebView2.ExecuteScriptAsync(
                        @"JSON.stringify({t:document.title||'', len:(document.body&&document.body.innerText||'').length})");
                    if (chk != null && chk.StartsWith("\""))
                        chk = System.Text.Json.JsonSerializer.Deserialize<string>(chk);
                    using var jd = System.Text.Json.JsonDocument.Parse(chk ?? "{}");
                    string title = jd.RootElement.GetProperty("t").GetString() ?? "";
                    int len = jd.RootElement.GetProperty("len").GetInt32();
                    bool challenging = title.Contains("Just a moment") || title.Contains("请稍候")
                                    || title.Contains("Attention Required") || len < 50;
                    if (!challenging) { pageReady = true; break; }
                }
                catch { }
            }
            if (!pageReady)
                Log.Write("WebView2 页面未就绪（可能仍在 Cloudflare 挑战），fetch 结果可能无效");

            // 用 WebView2 官方 postMessage 通道回传 fetch 结果：不依赖 window 全局变量，
            // 页面若发生导航也不会丢结果；且能拿到具体 status/error 便于诊断。
            var msgTcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            wv.CoreWebView2.WebMessageReceived += (s, e) =>
            {
                string m = e.WebMessageAsJson ?? "";
                if (m.Contains("nxresult")) msgTcs.TrySetResult(m);
            };
            string fetchJs = $@"(async () => {{
                try {{
                    const body = new URLSearchParams({{fid:'{fileScopedId}', game_id:'{GameId}', game_name:'{GameDomain}', nmm:'1'}});
                    const r = await fetch('{SiteBase}/Core/Libs/Common/Managers/Downloads?GenerateDownloadUrl', {{
                        method:'POST',
                        headers:{{'Content-Type':'application/x-www-form-urlencoded; charset=UTF-8','X-Requested-With':'XMLHttpRequest'}},
                        body: body.toString(), credentials:'include'
                    }});
                    const t = await r.text();
                    chrome.webview.postMessage({{tag:'nxresult', ok:true, status:r.status, text:t.slice(0,4000)}});
                }} catch(e) {{
                    chrome.webview.postMessage({{tag:'nxresult', ok:false, error:String(e)}});
                }}
            }})();";
            Log.Write("WebView2 注入 fetch, pageReady=" + pageReady + " url=" + wv.CoreWebView2.Source);
            await wv.CoreWebView2.ExecuteScriptAsync(fetchJs);

            string json = "{}";
            try
            {
                var msg = await msgTcs.Task.WaitAsync(TimeSpan.FromSeconds(25), ct);
                // postMessage 传的是对象，WebMessageAsJson 直接就是 {"tag":"nxresult",...}
                json = msg;
            }
            catch (TimeoutException)
            {
                Log.Write("WebView2 fetch 超时: 25秒未收到 nxresult");
                return (false, "", "后台浏览器获取凭证超时，请重试或改用「粘贴 nxm 链接」方式。");
            }
            Log.Write("WebView2 fetch parsed=" + json[..Math.Min(300, json.Length)]);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var okProp))
                return (false, "", "浏览器返回数据格式异常：" + json[..Math.Min(200, json.Length)]);
            if (!okProp.GetBoolean())
                return (false, "", "浏览器取下载凭证失败：" + root.GetProperty("error").GetString());
            int status = root.GetProperty("status").GetInt32();
            string text = root.GetProperty("text").GetString() ?? "";
            if (status == 403 || text.Contains("Just a moment") || text.Contains("Please log in"))
            {
                MarkLoggedOut();
                return (false, "", "Nexus 登录态已失效或被 Cloudflare 拦截，请在设置里重新登录 Nexus。");
            }
            string? directUrl = ExtractDownloadUrl(text);
            if (string.IsNullOrEmpty(directUrl))
            {
                Log.Write("WebView2 未找到下载链接, text前200=" + text[..Math.Min(200, text.Length)]);
                return (false, "", "网站未返回下载链接，请确认已登录且该文件可下载。");
            }
            return (true, directUrl, "已获取下载链接");
        }
        catch (OperationCanceledException) { return (false, "", "已取消"); }
        catch (Exception ex)
        {
            Log.Write("WebView2 取下载凭证失败: " + ex);
            return (false, "", "取下载凭证失败：" + ex.Message);
        }
        finally
        {
            try { hidden?.Dispatcher.Invoke(() => hidden.Close()); } catch { }
            wv?.Dispose();
        }
    }

    /// <summary>
    /// 从 GenerateDownloadUrl 的响应文本里提取下载地址。
    /// 实测新版返回 {"url":"https://files.nexus-cdn.com/..."} 签名直链；旧版可能返回 nxm:// 链接。
    /// </summary>
    public static string? ExtractDownloadUrl(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            using var jd = JsonDocument.Parse(text);
            if (jd.RootElement.ValueKind == JsonValueKind.Object)
            {
                string? u = GetJsonStr(jd.RootElement, "url");
                if (!string.IsNullOrEmpty(u)) return u;
                if (jd.RootElement.TryGetProperty("data", out var dd))
                {
                    u = GetJsonStr(dd, "url");
                    if (!string.IsNullOrEmpty(u)) return u;
                }
            }
        }
        catch { /* 非 JSON，走 nxm 兜底 */ }
        var m = Regex.Match(text, @"nxm://[^\s""'<>]+");
        return m.Success ? m.Value : null;
    }

    private static string GetJsonStr(JsonElement o, string key)
        => o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    private static async Task WaitForNavigation(WebView2 wv, int ms, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<CoreWebView2NavigationCompletedEventArgs>? handler = null;
        handler = (s, e) => { wv.CoreWebView2.NavigationCompleted -= handler; tcs.TrySetResult(true); };
        wv.CoreWebView2.NavigationCompleted += handler;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(ms);
        try { await tcs.Task.WaitAsync(cts.Token); } catch { /* 超时继续 */ }
    }
}
