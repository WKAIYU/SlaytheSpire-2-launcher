using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace Sts2Launcher.Services;

/// <summary>Windows 事件日志（Application Error / 事件 ID 1000）里的一条应用崩溃记录。</summary>
public sealed class WerCrashInfo
{
    /// <summary>崩溃时间（UTC）。</summary>
    public DateTime TimeUtc { get; set; }

    /// <summary>出错的应用程序名（如 SlayTheSpire2.exe）。</summary>
    public string AppName { get; set; } = "";

    /// <summary>出错模块名（如 SlayTheSpire2.exe / winmm.dll / d3d12.dll）。</summary>
    public string ModuleName { get; set; } = "";

    public string ModulePath { get; set; } = "";

    /// <summary>异常代码（十六进制，不带 0x，如 c0000005）。</summary>
    public string ExceptionCode { get; set; } = "";

    /// <summary>出错偏移（十六进制，不带 0x，如 0000000000a6f581）。</summary>
    public string FaultOffset { get; set; } = "";

    public uint ProcessId { get; set; }
}

/// <summary>
/// 读取 Windows 事件日志里的「Application Error」崩溃记录（WER）。
/// 游戏在启动几秒内就崩溃时 Godot 来不及写 godot.log，日志里什么都没有；
/// 但 Windows 一定会把崩溃记进事件日志（出错模块 + 偏移 + 异常代码），
/// 用它就能判断是主程序自身崩溃、还是联机补丁 / 显卡驱动等 DLL 崩的。
/// 只读，不修改任何系统状态；读不到（无权限 / wevtutil 不可用）时返回空列表。
/// </summary>
public static class WerCrashLog
{
    /// <summary>查询最近的 Application Error 事件，并按应用程序名过滤。</summary>
    public static List<WerCrashInfo> Recent(string appName = "SlayTheSpire2.exe", int max = 8)
    {
        var result = new List<WerCrashInfo>();
        try
        {
            var psi = new ProcessStartInfo("wevtutil")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("qe");
            psi.ArgumentList.Add("Application");
            psi.ArgumentList.Add("/q:*[System[Provider[@Name='Application Error']]]");
            psi.ArgumentList.Add("/c:" + Math.Max(max, 1) * 2);
            psi.ArgumentList.Add("/rd:true");
            psi.ArgumentList.Add("/f:xml");

            using var p = Process.Start(psi);
            if (p == null) return result;
            var xml = p.StandardOutput.ReadToEnd();
            try { p.WaitForExit(5000); } catch { }
            result = ParseEvents(xml, appName);
            if (result.Count > max) result = result.Take(max).ToList();
        }
        catch { /* 读不到事件日志不影响崩溃分析 */ }
        return result;
    }

    /// <summary>解析 wevtutil 输出的 &lt;Event&gt; 片段（多个 Event 直接拼接、没有根节点）。</summary>
    internal static List<WerCrashInfo> ParseEvents(string xml, string? appName = null)
    {
        var result = new List<WerCrashInfo>();
        if (string.IsNullOrWhiteSpace(xml)) return result;
        XDocument doc;
        try { doc = XDocument.Parse("<Events>" + xml + "</Events>"); }
        catch { return result; }
        var root = doc.Root;
        if (root == null) return result;

        // 事件 XML 带默认命名空间（xmlns='http://schemas.microsoft.com/win/2004/08/events/event'），
        // 这里统一按 LocalName 取元素，避免被命名空间挡住
        foreach (var ev in root.Elements().Where(e => e.Name.LocalName == "Event"))
        {
            var sys = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "System");
            var data = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "EventData");
            if (sys == null || data == null) continue;
            var t = sys.Elements().FirstOrDefault(e => e.Name.LocalName == "TimeCreated")
                ?.Attribute("SystemTime")?.Value;
            if (!DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var dto))
                continue;

            string Get(string name) => data.Elements()
                .Where(e => e.Name.LocalName == "Data")
                .FirstOrDefault(e => (string?)e.Attribute("Name") == name)?.Value ?? "";

            var info = new WerCrashInfo
            {
                TimeUtc = dto.UtcDateTime,
                AppName = Get("AppName"),
                ModuleName = Get("ModuleName"),
                ModulePath = Get("ModulePath"),
                ExceptionCode = Get("ExceptionCode"),
                FaultOffset = Get("FaultingOffset"),
                ProcessId = ParseHexUInt(Get("ProcessId"))
            };
            if (info.AppName.Length == 0 && info.ModuleName.Length == 0) continue;
            if (!string.IsNullOrEmpty(appName) &&
                !string.Equals(info.AppName, appName, StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(info);
        }
        return result;
    }

    /// <summary>本次运行期间产生的崩溃记录（按启动时间 + 进程号过滤）。</summary>
    public static List<WerCrashInfo> ForRun(string appName, DateTime startedUtc, uint? pid = null, int max = 8)
    {
        var start = startedUtc.Kind == DateTimeKind.Local ? startedUtc.ToUniversalTime() : startedUtc;
        return Recent(appName, Math.Max(max, 4))
            .Where(c => c.TimeUtc >= start.AddSeconds(-3))
            .Where(c => pid == null || c.ProcessId == 0 || c.ProcessId == pid.Value)
            .Take(max)
            .ToList();
    }

    private static uint ParseHexUInt(string s)
    {
        s = (s ?? "").Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }
}
