using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Sts2Launcher.Models;
using Sts2Launcher.Services;

namespace Sts2Launcher.Services;

/// <summary>
/// 一次游戏运行的崩溃上下文：由 GameLauncher 在启动前采集基线、退出时比对得出。
/// 全部是纯数据，便于分析与测试。
/// </summary>
public sealed class GameCrashContext
{
    /// <summary>本次是否判定为崩溃退出（非零退出码，或出现了新的 fatal 崩溃记录）。</summary>
    public bool Crashed { get; set; }

    /// <summary>游戏进程退出码；正常退出通常为 0，无法取得时为 null。</summary>
    public int? ExitCode { get; set; }

    /// <summary>本次是否以「加 Mod」模式启动。</summary>
    public bool Modded { get; set; }

    /// <summary>本次运行期间新增 / 更新的 Sentry 崩溃记录目录（含 __sentry-event / breadcrumb）。</summary>
    public List<string> NewSentryRuns { get; set; } = new();

    /// <summary>游戏日志路径（godot.log），可能为 null。</summary>
    public string? GodotLogPath { get; set; }

    /// <summary>启动时刻（UTC），用于从日志里截取本次运行的内容。</summary>
    public DateTime? StartedUtc { get; set; }

    /// <summary>
    /// 启动器已识别出的「前置库 Mod」名称（被其它 Mod 声明为 dependency 的那些）。
    /// 来自 ModScanner 的 IsDependency，是判定前置的权威依据；可为空（测试/无清单场景）。
    /// </summary>
    public List<string> PrerequisiteMods { get; set; } = new();

    /// <summary>
    /// 启动器扫出来的重复 Mod（同一个 mod id 装了多份），形如 "id（DirA / DirB）"。
    /// 由调用方从 ModScanner.Scan() 计算后填入；为空表示没有重复。
    /// </summary>
    public List<string> DuplicateMods { get; set; } = new();

    /// <summary>
    /// 本次运行期间 Windows 事件日志（Application Error）里的崩溃记录。
    /// 游戏来不及写 godot.log 就崩时，这是唯一能拿到「出错模块 + 偏移 + 异常代码」的来源。
    /// </summary>
    public List<WerCrashInfo> WerCrashes { get; set; } = new();
}

/// <summary>
/// 一场游戏崩溃的分析结果。原因与建议直接喂给 ErrorAnalysisDialog。
/// </summary>
public sealed class GameCrashAnalysis
{
    public string Cause { get; set; } = "未知崩溃";
    public List<string> Suggestions { get; set; } = new();
    /// <summary>从日志 / 崩溃记录里摘出的关键错误行（供弹窗「原始错误信息」展示）。</summary>
    public List<string> Evidence { get; set; } = new();
    /// <summary>检测到的可疑「前置库 Mod」名称（如 BaseLib / RitsuLib），可能为空。结论里只显示这些。</summary>
    public List<string> SuspectMods { get; set; } = new();

    /// <summary>
    /// 日志里点名的「出错 Mod」（非前置库，如 Harmony 补丁安装失败的 DanmakuSpire）。
    /// 与 SuspectMods 分开：前者是真正写坏补丁 / 报类型缺失的 Mod，后者只是被依赖的前置库。
    /// </summary>
    public List<string> CulpritMods { get; set; } = new();

    /// <summary>是否识别到了前置库 Mod（用于弹窗标注「前置」）。</summary>
    public bool HasPrerequisite => SuspectMods.Count > 0;

    public bool IsError { get; set; } = true;
}

/// <summary>
/// 游戏崩溃分析器（纯逻辑，无 WPF 依赖）：
///   1. 从 sentry 的 fatal 记录与 godot.log 里提取真实异常文本；
///   2. 按「Steam 初始化 / .NET 运行时 / 内存 / 原生 DLL / 版本不兼容 / 初始化异常 /
///      清单损坏 / 存档 / 依赖 / 权限磁盘 / 渲染驱动 / Mod 冲突 / 本体文件」等归类；
///   3. 给出可操作的解决建议与摘录的错误证据。
/// 判定与提取全部只读，不改游戏任何文件。
///
/// 规则顺序 = 越具体越靠前，命中即返回；每条规则的条件都写成明确的关键词 / 正则组合，
/// 避免像「日志里出现 failed 就算错」这种宽泛条件误伤（正常日志里有大量 "0 failed"）。
/// </summary>
public static class GameCrashAnalyzer
{
    /// <summary>根据崩溃上下文分析原因；非崩溃时返回 null。</summary>
    public static GameCrashAnalysis? Analyze(GameCrashContext ctx)
    {
        if (ctx == null || !ctx.Crashed) return null;

        var evidence = CollectEvidence(ctx);
        var suspects = DetectSuspectMods(evidence, ctx);
        var culprits = DetectCulpritMods(evidence);

        // Harmony 补丁安装失败时，日志已经点名了写坏补丁的普通 Mod（如 DanmakuSpire）；
        // 前置库只有和补丁失败出现在同一行里才算可疑，避免把「DanmakuSpire 补丁失败」误报成「RitsuLib 不兼容」。
        var harmonyLines = evidence.Where(IsHarmonyFailureLine).ToList();
        if (harmonyLines.Count > 0)
        {
            var joined = string.Join("\n", harmonyLines);
            suspects = suspects.Where(s => joined.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }
        else
        {
            // 联机消息反序列化失败同理：只有出现在联机报错行里的前置库才算可疑
            var netLines = evidence.Where(IsNetMessageLine).ToList();
            if (netLines.Count > 0)
            {
                var joined = string.Join("\n", netLines);
                suspects = suspects.Where(s => joined.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            }
        }

        var analysis = Classify(evidence, suspects, ctx);
        analysis.Evidence = evidence.Take(8).ToList();
        analysis.SuspectMods = suspects;
        analysis.CulpritMods = culprits;
        return analysis;
    }

    // ===== 证据提取 =====

    /// <summary>异常类型名（如 TypeLoadException / NullReferenceException）。大小写敏感，避免误伤普通英文。</summary>
    private static readonly Regex RxExceptionType = new(@"\b[A-Z][A-Za-z0-9_]*Exception\b", RegexOptions.Compiled);

    /// <summary>.NET 崩溃栈帧：at Namespace.Type.Method(...)。</summary>
    private static readonly Regex RxStackFrame = new(@"^at\s+[\w.<>+`]+[\.(]", RegexOptions.Compiled);

    /// <summary>Fatal error. 0xC0000005 这类运行时致命错误行。</summary>
    private static readonly Regex RxFatal = new(@"^Fatal error\b", RegexOptions.Compiled);

    /// <summary>Process Exit: PID 123, Exit Code 0xc0000005。</summary>
    private static readonly Regex RxExitCode = new(@"Exit Code\s+0x[0-9A-Fa-f]{8}", RegexOptions.Compiled);

    /// <summary>一行日志是否值得作为崩溃证据收集。</summary>
    internal static bool IsErrorLine(string l)
    {
        if (l.Length < 8) return false;
        if (l.Contains("[ERROR]") || l.StartsWith("ERROR:") || l.StartsWith("ERROR ")) return true;
        if (l.Contains("--->") || l.StartsWith("System.")) return true;
        if (RxExceptionType.IsMatch(l)) return true;
        if (RxStackFrame.IsMatch(l)) return true;
        if (RxFatal.IsMatch(l)) return true;
        if (RxExitCode.IsMatch(l)) return true;
        return HasAny(l,
            "Unhandled exception", "Unable to load DLL",
            "0xC0000005", "0xC0000409", "0xC00000FD", "0xC0000135",
            "SteamInternal_SteamAPI_Init", "Steamworks initialization failed", "SteamAPI_Init failed",
            "Failed to load game data", "Failed to load pck");
    }

    /// <summary>
    /// godot.log 是否来自本次运行：Godot 的日志是缓冲写入，启动几秒内就崩溃时可能一个字都没落盘，
    /// 此时 godot.log 还是上一局的内容——绝不能拿旧日志里的报错当成这次崩溃的证据（否则会把上一局
    /// 的无关异常，比如每日挑战成绩上传失败，误判成这次崩溃的原因）。
    /// 没有提供启动时间（旧调用 / 单元测试）时不过滤，视为可用。
    /// </summary>
    internal static bool HasFreshGameLog(GameCrashContext ctx)
    {
        if (ctx == null) return false;
        if (string.IsNullOrEmpty(ctx.GodotLogPath) || !File.Exists(ctx.GodotLogPath)) return false;
        if (ctx.StartedUtc is not DateTime started) return true;
        try
        {
            var startUtc = started.Kind == DateTimeKind.Local ? started.ToUniversalTime() : started;
            var lastWrite = File.GetLastWriteTimeUtc(ctx.GodotLogPath);
            // 留 2 秒容差：文件时间与启动时间戳的计时粒度 / 时钟误差
            return lastWrite >= startUtc.AddSeconds(-2);
        }
        catch { return false; }
    }

    /// <summary>
    /// 收集错误证据：优先 sentry fatal 记录（信息最全），再 godot.log 的 [ERROR] / 异常栈行。
    /// </summary>
    internal static List<string> CollectEvidence(GameCrashContext ctx)
    {
        var result = new List<string>();

        foreach (var run in ctx.NewSentryRuns)
        {
            foreach (var name in new[] { "__sentry-breadcrumb1", "__sentry-event" })
            {
                var path = Path.Combine(run, name);
                if (!File.Exists(path)) continue;
                foreach (var line in ExtractErrorLines(path))
                    AddUnique(result, line);
            }
        }

        // 信息量大的行（带异常类型 / Mod 名）排前面，弹窗里优先展示
        result.Sort((x, y) => InfoScore(y).CompareTo(InfoScore(x)));

        // godot.log：只采信「本次运行写过」的日志，避免上一局的旧日志冒充本次崩溃证据
        if (!string.IsNullOrEmpty(ctx.GodotLogPath) && File.Exists(ctx.GodotLogPath))
        {
            if (!HasFreshGameLog(ctx))
            {
                Log.Write("本次运行没有写出新的 godot.log（仍是上一局的旧日志），已忽略旧日志里的报错以免误判。");
            }
            else
            {
                string[] lines;
                try { lines = File.ReadAllLines(ctx.GodotLogPath); }
                catch { lines = Array.Empty<string>(); }

                foreach (var raw in lines)
                {
                    var l = raw.Trim();
                    if (!IsErrorLine(l)) continue;

                    // 已知噪声：正常的 Steamworks 信息行、资源泄漏提示
                    if (l.Contains("Steamworks") && l.Contains("[INFO]")) continue;
                    if (l.Contains("RID") && l.Contains("leaked")) continue;
                    if (l.Contains("shaders") && l.Contains("never freed")) continue;
                    if (l.Contains("resources still in use")) continue;

                    AddUnique(result, l);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// 从 Sentry 的二进制（MessagePack）记录里提取可读的错误行。
    /// 这些文件里错误文本是明文 UTF-8，只是夹在 msgpack 控制字节之间，
    /// 因此逐段取出可打印字符，再按关键字筛选即可，无需引入 msgpack 依赖。
    /// </summary>
    internal static List<string> ExtractErrorLines(string filePath)
    {
        var result = new List<string>();
        string text;
        try { text = File.ReadAllText(filePath, Encoding.UTF8); }
        catch { return result; }

        var segments = text.Split('\n', '\r');
        foreach (var seg in segments)
        {
            var clean = StripControlChars(seg);
            if (clean.Length < 12) continue;
            if (!LooksLikeError(clean)) continue;
            // 去掉 msgpack 头部：（message… 前缀
            var trimmed = TrimMsgpackNoise(clean);
            AddUnique(result, trimmed);
        }
        return result;
    }

    /// <summary>msgpack 里提取出的文本行是否像错误（供 Sentry 提取用，条件同样要收着写）。</summary>
    private static bool LooksLikeError(string s)
    {
        return s.Contains("Could not load type", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Unable to load one or more", StringComparison.OrdinalIgnoreCase)
            || s.Contains("TypeLoadException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("AmbiguousMatchException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("NullReferenceException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("MissingMethodException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("MissingFieldException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("FileNotFoundException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("DllNotFoundException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("BadImageFormatException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("OutOfMemoryException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("StackOverflowException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("AccessViolationException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("InvalidDataException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("JsonException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("JsonReaderException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("UnauthorizedAccessException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Unable to load DLL", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Fatal error", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Unhandled exception", StringComparison.OrdinalIgnoreCase)
            || s.Contains("SteamInternal_SteamAPI_Init", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Steamworks initialization failed", StringComparison.OrdinalIgnoreCase)
            || s.Contains("0xC0000005", StringComparison.OrdinalIgnoreCase)
            || s.Contains("0xC0000409", StringComparison.OrdinalIgnoreCase)
            || s.Contains("0xC00000FD", StringComparison.OrdinalIgnoreCase)
            || s.Contains("runtime initialization did not complete", StringComparison.OrdinalIgnoreCase)
            || (s.Contains("Exception", StringComparison.OrdinalIgnoreCase)
                && (s.Contains("mod", StringComparison.OrdinalIgnoreCase)
                    || s.Contains("--->", StringComparison.Ordinal)
                    || s.StartsWith("System.", StringComparison.Ordinal)))
            || s.Contains("does not declare min game version", StringComparison.OrdinalIgnoreCase)
            || s.Contains("Detected old-style dependencies", StringComparison.OrdinalIgnoreCase)
            || s.Contains("HarmonyException", StringComparison.OrdinalIgnoreCase)
            || s.Contains("not found in method", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripControlChars(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c == '\t' || c >= ' ') sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    private static string TrimMsgpackNoise(string s)
    {
        // msgpack 串常表现为 “<乱码>message<乱码>真正的文本”，
        // 找到最后一个 "message" 之后开始截取，能去掉大部分前缀噪声。
        var idx = s.LastIndexOf("message", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0 && idx + 7 < s.Length)
            return s[(idx + 7)..].TrimStart(' ', '\uFFFD');
        return s.TrimStart('\uFFFD', ' ');
    }

    // ===== 可疑 Mod 识别 =====

    /// <summary>
    /// 框架 / 引擎 / 日志级别等「不是 Mod」的名词。日志里它们出现频率很高
    /// （尤其 Harmony——所有 Mod 共用的补丁框架），必须排除，否则会把元凶指错。
    /// </summary>
    private static readonly HashSet<string> NonModNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Harmony", "HarmonyLib", "sts2", "MegaCrit", "Godot", "System", "Microsoft",
        "Newtonsoft", "Sentry", "Task", "Exception", "ERROR", "INFO", "WARN", "WARNING",
        "DEBUG", "TRACE", "Core", "Models", "Entities", "Nodes", "Screens", "Services",
        "Compatibility", "Monitor", "Rules", "Patch", "Patches", "Multiplayer", "ModManager"
    };

    /// <summary>
    /// 从崩溃证据里识别「前置库 Mod」，结论只返回前置库，普通 Mod 不进结论。
    /// 前置库的两个判定依据（满足其一即可）：
    ///   1) 出现在 ctx.PrerequisiteMods 里（启动器 ModScanner 依据清单依赖识别，权威）；
    ///   2) 名字以 Lib / Library 结尾，或含 "Lib"（如 BaseLib / RitsuLib / HonkaiLib / JmcModLib /
    ///      MinionLib / Patchoulib / MomoLib），适配日志里有、启动器尚未扫描到的情形。
    /// Harmony / HarmonyLib 等框架词一律排除。
    /// </summary>
    internal static List<string> DetectSuspectMods(List<string> evidence, GameCrashContext ctx)
    {
        var suspects = new List<string>();
        var all = string.Join("\n", evidence);
        var prereqs = ctx.PrerequisiteMods ?? new List<string>();

        // 先从日志里抽出所有候选 Mod 名（各格式），再筛出其中的前置库。
        var candidates = new List<string>();
        foreach (Match m in Regex.Matches(all, @"\[([A-Za-z][A-Za-z0-9_]{2,40})\]"))
            TryAddCandidate(candidates, m.Groups[1].Value);
        foreach (Match m in Regex.Matches(all, @"(?:initializer for|in type)\s+'([A-Za-z][A-Za-z0-9_]{2,40})\."))
            TryAddCandidate(candidates, m.Groups[1].Value);
        foreach (Match m in Regex.Matches(all, @"from assembly\s+'([A-Za-z][A-Za-z0-9_]{2,40}),"))
            TryAddCandidate(candidates, m.Groups[1].Value);
        foreach (Match m in Regex.Matches(all, @"\bMod\s+([A-Za-z][A-Za-z0-9_]{2,40})\b", RegexOptions.IgnoreCase))
            TryAddCandidate(candidates, m.Groups[1].Value);
        foreach (Match m in Regex.Matches(all, @"'([A-Za-z][A-Za-z0-9_]{2,40})'[^']*initialization did not complete", RegexOptions.IgnoreCase))
            TryAddCandidate(candidates, m.Groups[1].Value);

        // 1) 启动器识别的前置库：候选名或证据文本里出现即标记
        foreach (var p in prereqs)
        {
            if (string.IsNullOrWhiteSpace(p) || NonModNames.Contains(p)) continue;
            var normalized = NormalizePrereqName(p);
            if (string.IsNullOrEmpty(normalized)) continue;
            // 证据里出现过（候选名匹配，或原文包含，兼容中文显示名）
            if (candidates.Any(c => NamesEqual(c, normalized))
                || all.IndexOf(normalized, StringComparison.OrdinalIgnoreCase) >= 0)
                AddUnique(suspects, normalized);
        }

        // 2) 名字启发式：Lib / Library 结尾（或含小写 lib），自动识别所有前置库
        //    先归一化：目录名带前缀的（如 STS2-RitsuLib）与 mod id（RitsuLib）合并成同一条
        foreach (var c in candidates)
        {
            var n = NormalizePrereqName(c);
            if (LooksLikeLibrary(n) && !NonModNames.Contains(n))
                AddUnique(suspects, n);
        }

        return suspects;
    }

    /// <summary>
    /// 这一行是不是「Harmony 补丁安装失败 / 补丁参数与游戏方法签名不匹配」：
    /// 典型如 HarmonyException: Patching exception in method ...、
    /// Parameter "characterModel" not found in method ...、中文日志「补丁安装失败」。
    /// </summary>
    internal static bool IsHarmonyFailureLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        return HasAny(line, "HarmonyException", "Patching exception in method", "补丁安装失败",
                      "PatchClassProcessor", "Harmony patch failed")
            || HasRx(line, @"Parameter\s+[""'][A-Za-z_][A-Za-z0-9_]*[""']\s+not found in method")
            || HasRx(line, @"not found in method\b");
    }

    /// <summary>
    /// 这一行是不是「联机网络消息异常」：收到无法识别的联机消息 / 反序列化失败。
    /// 典型如 Received message with length 76 and first byte 66 that is not a valid message ID!、
    /// NetMessageBus.TryDeserializeMessage、SteamUtil.ProcessMessages。
    /// </summary>
    internal static bool IsNetMessageLine(string line)
    {
        if (string.IsNullOrEmpty(line)) return false;
        return HasAny(line, "not a valid message ID", "TryDeserializeMessage", "NetMessageBus",
                      "NetClientGameService", "NetServerGameService", "SteamUtil.ProcessMessages",
                      "OnPacketReceived");
    }

    /// <summary>
    /// 从错误行里点名「真正出错的 Mod」（非前置库、非引擎 / 框架）：
    ///   1) 行里的 [ModName] 日志标签（[INFO] [DanmakuSpire] ...）；
    ///   2) 补丁类命名空间第一段（DanmakuSpire.DanmakuSpireCode...）；
    ///   3) in type 'X.' / from assembly 'X,' / initializer for 'X.'。
    /// 前置库（Lib / Library 结尾）不算，它们走 SuspectMods。
    /// </summary>
    internal static List<string> DetectCulpritMods(List<string> evidence)
    {
        var result = new List<string>();
        if (evidence == null) return result;
        foreach (var line in evidence)
        {
            if (string.IsNullOrEmpty(line)) continue;
            if (!IsModFailureLine(line)) continue;
            foreach (var name in ModNamesInLine(line))
            {
                if (NonModNames.Contains(name)) continue;
                if (LooksLikeLibrary(NormalizePrereqName(name))) continue;
                AddUnique(result, name);
            }
        }
        return result;
    }

    /// <summary>这一行是否像某个 Mod 自己的报错（异常 / 补丁失败 / 类型方法缺失 / 初始化失败）。</summary>
    private static bool IsModFailureLine(string line)
    {
        return IsHarmonyFailureLine(line)
            || HasAny(line, "Exception", "Could not load type", "TypeLoad", "MissingMethod",
                      "MissingField", "AmbiguousMatch", "runtime initialization did not complete",
                      "initializer", "Harmony patch");
    }

    /// <summary>一行里出现的候选 Mod 名（各格式），只做提取不做筛选。</summary>
    private static IEnumerable<string> ModNamesInLine(string line)
    {
        foreach (Match m in Regex.Matches(line, @"\[([A-Za-z][A-Za-z0-9_]{2,40})\]"))
            yield return m.Groups[1].Value;
        foreach (Match m in Regex.Matches(line, @"(?:initializer for|in type)\s+'([A-Za-z][A-Za-z0-9_]{2,40})\."))
            yield return m.Groups[1].Value;
        foreach (Match m in Regex.Matches(line, @"from assembly\s+'([A-Za-z][A-Za-z0-9_]{2,40}),"))
            yield return m.Groups[1].Value;
        // 命名空间第一段：只取点号链的头部（前面不能是字母数字或点），避免把
        // DanmakuSpire.DanmakuSpireCode.GameIntegration.Rules 里的 GameIntegration 也当成 Mod 名
        foreach (Match m in Regex.Matches(line, @"(?:^|[^A-Za-z0-9_.])([A-Za-z][A-Za-z0-9_]{2,40})\.[A-Za-z]"))
            yield return m.Groups[1].Value;
    }

    /// <summary>
    /// 从 Harmony 补丁失败证据里取「目标方法 + 缺失的参数名」，
    /// 如 "NCharacterSelectScreen.SelectCharacter，参数 characterModel 不存在"。取不到返回空串。
    /// </summary>
    internal static string ExtractPatchTarget(IEnumerable<string> evidence)
    {
        string type = "", method = "", param = "";
        foreach (var line in evidence ?? Enumerable.Empty<string>())
        {
            if (method.Length == 0)
            {
                var m = Regex.Match(line, @"([A-Za-z_][A-Za-z0-9_]*)::([A-Za-z_][A-Za-z0-9_]*)\s*\(");
                if (m.Success)
                {
                    type = m.Groups[1].Value;
                    method = m.Groups[2].Value;
                }
            }
            if (param.Length == 0)
            {
                var pm = Regex.Match(line, @"Parameter\s+[""']([A-Za-z_][A-Za-z0-9_]*)[""']\s+not found in method");
                if (pm.Success) param = pm.Groups[1].Value;
            }
            if (method.Length > 0 && param.Length > 0) break;
        }
        if (method.Length == 0) return "";
        return (type.Length > 0 ? type + "." : "") + method
               + (param.Length > 0 ? "，参数 " + param + " 不存在" : "");
    }

    /// <summary>
    /// 前置库的目录名常带版本号/前缀/标点（如 "RitsuLib 0.107.1"、"BaseLib.v3.4.8"、"STS2-RitsuLib"），
    /// 统一取其中开头的 Lib 名（RitsuLib / BaseLib），目录名与 mod id 才能对上、去重。
    /// </summary>
    internal static string NormalizePrereqName(string raw)
    {
        var s = (raw ?? "").Trim();
        var m = Regex.Match(s, @"(?:^|[^A-Za-z0-9_])([A-Za-z][A-Za-z0-9_]*Lib(?:rary)?)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : s;
    }

    private static bool NamesEqual(string a, string b)
        => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>是否像前置库名：以 Lib / Library 结尾，或中间含 Lib 但不是 HarmonyLib 等框架。</summary>
    private static bool LooksLikeLibrary(string name)
    {
        if (NonModNames.Contains(name)) return false;
        return Regex.IsMatch(name, @"Lib(rary)?$", RegexOptions.IgnoreCase);
    }

    private static void TryAddCandidate(List<string> candidates, string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return;
        if (NonModNames.Contains(raw)) return;
        AddUnique(candidates, raw.Trim());
    }

    // ===== 归类规则 =====

    private static bool Has(string text, string needle)
        => text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool HasAny(string text, params string[] needles)
        => needles.Any(n => Has(text, n));

    private static bool HasRx(string text, string pattern)
        => Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase);

    /// <summary>把 WER 的十六进制偏移（0000000000a6f581）格式化成「 +0xa6f581」；空则返回空串。</summary>
    internal static string FormatHexOffset(string? raw)
    {
        var s = (raw ?? "").Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        s = s.TrimStart('0');
        return s.Length == 0 ? "" : " +0x" + s.ToLowerInvariant();
    }

    /// <summary>这个出错模块名是不是联机补丁 / 破解补丁常用的代理 DLL 或 Steam 相关库。</summary>
    internal static bool IsProxyModuleName(string? moduleName)
    {
        var n = (moduleName ?? "").Trim();
        if (n.Length == 0) return false;
        foreach (var p in new[]
                 {
                     "winmm.dll", "version.dll", "dwmapi.dll", "dbghelp.dll", "msacm32.dll",
                     "d3d9.dll", "d3d11.dll", "dxgi.dll", "opengl32.dll",
                     "xinput1_3.dll", "xinput9_1_0.dll", "direct64.dll",
                     "steamfix64.dll", "sts2netfix.dll", "steam_api64.dll"
                 })
            if (string.Equals(n, p, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static GameCrashAnalysis Make(string cause, params string[] suggestions)
        => new() { Cause = cause, Suggestions = suggestions.ToList(), IsError = true };

    /// <summary>把退出码当无符号 32 位看（Process.ExitCode 是有符号 int）。</summary>
    private static uint AsUInt(int code) => unchecked((uint)code);

    private static GameCrashAnalysis Classify(List<string> evidence, List<string> suspects, GameCrashContext ctx)
    {
        var all = string.Join("\n", evidence);

        // ---------- 1) Steam 模拟器 DLL 缺失 ----------
        // 只认「加载不到 steam_api64」这类明确文本，别把普通 Mod 的 DllNotFound 算进来
        bool steamDllMissing =
            HasRx(all, @"Unable to load DLL ['""]?steam_api64")
            || (Has(all, "DllNotFoundException") && Has(all, "steam_api64"))
            || (Has(all, "steam_api64") && (Has(all, "0x8007007E") || Has(all, "找不到指定的模块")));
        if (steamDllMissing)
        {
            return Make(
                "Steam 组件缺失：游戏加载不到 steam_api64.dll（被导入流程跳过，或被杀软隔离）",
                "到「游戏本体」页重新导入一次本体包：启动器会把包里的 steam_api64.dll 补回 data_sts2_windows_x86_64\\。",
                "确认 data_sts2_windows_x86_64\\steam_api64.dll 还在；如果不在，多半是杀毒软件隔离了它，先把游戏目录加入白名单再恢复。",
                "用「原版运行」启动一次对比：原版能进说明只是这个文件的问题。");
        }

        // ---------- 2) Steam 初始化崩溃（联机补丁 / SteamFix / 代理 DLL） ----------
        bool steamInitCrash =
            Has(all, "SteamInternal_SteamAPI_Init")
            || (Has(all, "SteamAPI_Init") && HasAny(all, "0xC0000005", "AccessViolation", "Fatal error"))
            || (Has(all, "Steamworks") && Has(all, "Fatal error"))
            || (Has(all, "SteamFix") && HasAny(all, "0xC0000005", "Fatal error", "Failed"));
        if (steamInitCrash)
        {
            return Make(
                "Steam 初始化崩溃：Steam 联机补丁（SteamFix 等代理 DLL）没有成功接管 Steam，SteamAPI_Init 直接崩溃",
                "没装联机补丁的话：检查游戏目录里有没有 winmm.dll / version.dll / d3d12.dll / d3d9.dll 这类「代理 DLL」（破解补丁带的），先把它们移走再启动。",
                "装了联机补丁（SteamFix）的话：确认补丁 6 个文件齐全且没被杀软隔离；用「以管理员身份运行」启动游戏；Steam 客户端要开着并已登录。",
                "可把 SteamFix.ini 里的 Overlay=true 改成 false 再试（Overlay 钩子在某些新显卡/驱动上会冲突）。",
                "不联机的话，把补丁文件移走，用「原版运行」或普通「加 Mod 运行」即可。");
        }

        // ---------- 2b) Steam 初始化返回失败（没崩，但 Steam 不可用） ----------
        bool steamInitFailed =
            HasAny(all, "Steamworks initialization failed", "SteamAPI_Init failed")
            || HasRx(all, @"SteamAPI_Init\(\)\s*(returned\s*)?false");
        if (steamInitFailed)
        {
            return Make(
                "Steam 初始化失败（Steam 未运行 / 未登录 / 当前账号没有这个游戏）",
                "启动 Steam 客户端并登录后再启动游戏；联机 Mod 必须依赖 Steam 在线。",
                "如果这个账号没有购买游戏：单机用「原版运行」或普通加 Mod 运行不受影响；联机需要正版账号或联机补丁。",
                "重启 Steam 后再试一次；仍失败就检查 Steam 是否被防火墙 / 加速器拦截。");
        }

        // ---------- 3) 栈溢出 ----------
        if (HasAny(all, "StackOverflowException", "stack overflow"))
        {
            return Make(
                "栈溢出（StackOverflowException）：某个 Mod 的递归 / 循环调用把调用栈打爆了",
                "回想崩溃前最后装的 / 最后启用的 Mod，先禁用它再启动。",
                "「加载诊断」里能看到每个 Mod 的加载结果；逐个禁用定位到具体是哪个 Mod。",
                "如果刚更新了游戏版本，多半是该 Mod 还没适配，等更新或回滚游戏版本。");
        }

        // ---------- 6d) Steam 每日挑战 / 排行榜成绩上传失败 ----------
        // 典型日志：
        //   ERROR: Invalid Task ID
        //   [ERROR] System.IO.IOException: Steam score upload failed!
        //   at MegaCrit.Sts2.Core.Platform.Steam.SteamLeaderboardStrategy.UploadLocalScore(...)
        //   at MegaCrit.Sts2.Core.Daily.DailyRunUtility.UploadScore(...)
        //   at MegaCrit.Sts2.Core.Helpers.TaskHelper.LogTaskExceptions(Task task)
        // 每日挑战结算时向 Steam 排行榜上传成绩失败（Steamworks 调用返回无效任务句柄）。游戏用
        // TaskHelper.LogTaskExceptions 记下这条异常后通常继续运行；它本身不是致命栈，但说明 Steam 接口 /
        // steam_api64 状态异常（联机补丁替换了 steam_api64.dll 时最常见），也可能伴随随后的访问冲突。
        bool steamScoreUpload =
            HasAny(all, "Steam score upload failed", "UploadLocalScore", "SteamLeaderboardStrategy",
                    "DailyRunUtility.UploadScore")
            || (Has(all, "Invalid Task ID") && HasAny(all, "Steam", "DailyRun", "Leaderboard", "score upload"));
        // 日志里同时有真正的致命栈（Fatal error / AccessViolationException）时，让后面的 coreclr 规则优先，
        // 成绩上传失败只是被 TaskHelper 记下来的非致命任务异常，不是崩溃元凶
        bool hasFatalStack = HasRx(all, @"Fatal error\.\s*0x[0-9A-Fa-f]{8}")
            || HasAny(all, "AccessViolationException", "Unhandled exception");
        if (steamScoreUpload && !hasFatalStack)
        {
            var scoreCulprits = DetectCulpritMods(evidence);
            bool scoreExit5 = ctx.ExitCode is int sc && AsUInt(sc) == 0xC0000005;
            var scoreTips = new List<string>
            {
                "日志里的「Steam score upload failed!」+「Invalid Task ID」表示每日挑战结算时向 Steam 排行榜上传成绩失败（Steamworks 调用返回无效的任务句柄），是 Steam 接口 / steam_api64 的问题，不是存档或显卡问题。",
                "装了联机补丁优先排查它：联机补丁会替换 data_sts2_windows_x86_64\\steam_api64.dll 并加载 winmm.dll 等代理 DLL，对排行榜 / 每日挑战上传支持不完整，容易出现 Invalid Task ID。到「设置 → 联机补丁」点「一键关闭联机补丁」，或直接用「原版运行」对比。",
                "没装联机补丁：确认 Steam 客户端已启动并在线（不是离线模式）、网络正常，重启 Steam 后再启动游戏；在 Steam 里验证游戏文件完整性，确保 steam_api64.dll 是原版。",
                "如果只在每日挑战结算 / 上传成绩时退出：先开普通模式（非每日挑战）或断网单机测试，确认是否只在联网上传成绩时触发。",
                scoreCulprits.Count > 0
                    ? $"日志里还点名了 {string.Join(" / ", scoreCulprits.Take(4))}：如果它们改过角色 / UI / 结算界面，先把这些 Mod 全部禁用再打一次每日挑战对比。"
                    : "仍以 0xC0000005 退出且没有致命错误栈：把设置 → 内存的上限改成「自动 / 关闭」，并逐个禁用 Mod 定位（先禁用最近启用 / 更新的 Mod）。"
            };
            return Make(
                "Steam 每日挑战 / 排行榜成绩上传失败（Steam score upload failed / Invalid Task ID）"
                + (scoreExit5 ? "，随后进程以 0xC0000005（访问冲突）退出" : ""),
                scoreTips.ToArray());
        }

        // ---------- 4) .NET 运行时致命错误（coreclr 访问冲突 / 快速失败） ----------
        bool coreclrFatal =
            HasRx(all, @"Fatal error\.\s*0x[0-9A-Fa-f]{8}")
            || HasAny(all, "AccessViolationException", "0xC0000005", "0xC0000409");
        if (coreclrFatal)
        {
            return Make(
                "游戏 .NET 运行时崩溃（coreclr 访问冲突 / 快速失败），不是普通的 Mod 异常",
                "先在设置 → 内存 里把「内存上限」改成「自动 / 关闭」再启动：上限过低会让游戏在初始化阶段直接崩。",
                "用「原版运行」启动一次：原版也崩 → 是本体 / 驱动 / 系统层的问题；原版正常 → 是某个 Mod 的原生调用或 Harmony 补丁。",
                "加 Mod 时逐个禁用定位；同时检查显卡驱动与覆盖层软件（加速器、录屏、Kook 等）。",
                "把弹窗下方的原始错误信息复制出来，能帮助进一步判断。");
        }

        // ---------- 5) 内存不足 ----------
        if (HasAny(all, "OutOfMemoryException", "Cannot allocate memory", "bad_alloc", "Not enough memory", "内存不足"))
        {
            return Make(
                "内存不足（OutOfMemory）：游戏申请不到内存",
                "设置 → 内存：把内存上限调大，或直接改回「自动 / 关闭」。",
                "减少同时启用的 Mod 数量，尤其是大型内容 Mod。",
                "关掉后台占内存的程序（浏览器、录屏、模拟器）后再启动；32 位系统请改用 64 位。");
        }

        // ---------- 6) 原生 DLL 缺失 / 位数不匹配 ----------
        if (HasAny(all, "DllNotFoundException", "Unable to load DLL", "BadImageFormatException", "0x8007007E"))
        {
            return Make(
                "缺少运行库 DLL，或 DLL 位数不匹配（DllNotFoundException / BadImageFormatException）",
                "看弹窗下方原始错误里点名的 DLL 属于哪个 Mod：重新下载 / 更新那个 Mod。",
                "BadImageFormatException 一般是 32 位 DLL 被 64 位游戏加载（或反过来），换对应位数的版本。",
                "DllNotFoundException 还可能是没装 VC++ 运行库（Visual C++ 2015-2022 x64 Redistributable）。");
        }

        // ---------- 6b) Harmony 补丁安装失败 / 补丁参数与游戏方法签名不匹配 ----------
        // 典型日志：
        //   [INFO] [DanmakuSpire] [Harmony] 补丁安装失败，其他补丁继续：... | HarmonyLib.HarmonyException: Patching exception in method ...::SelectCharacter(...)
        //   ---> System.Exception: Parameter "characterModel" not found in method ...::SelectCharacter(...)
        // 这是「Mod 按旧版游戏写补丁、新版游戏改了方法签名」，元凶是写这个补丁的 Mod，而不是它依赖的前置库。
        if (IsHarmonyFailureLine(all))
        {
            var culprits = DetectCulpritMods(evidence);
            var target = ExtractPatchTarget(evidence);
            var who = culprits.Count > 0 ? string.Join(" / ", culprits.Take(3)) : "某个 Mod";
            return Make(
                $"Mod 与当前游戏版本不兼容：{who} 的 Harmony 补丁安装失败" +
                (target.Length > 0 ? $"（{target}）" : ""),
                $"日志点名的是 {who} 的补丁：先把 {who} 更新到适配当前游戏版本的最新版；没有新版就在「Mod」页取消勾选禁用它再启动。",
                "「Parameter ... not found in method」表示这个 Mod 按旧版游戏的方法参数写补丁，而当前游戏已经改了这个方法签名——和存档、显卡无关，也不是前置库的问题。",
                "报错里的前置库（如 BaseLib / RitsuLib）只是被依赖的库，不一定是元凶；只有它们自己也报类型 / 方法缺失时才需要一起更新。",
                "「补丁安装失败，其他补丁继续」说明游戏带着残缺补丁继续运行，后面容易出现访问冲突（0xC0000005）等崩溃。",
                "找不到适配新版游戏的 Mod 时，可在「游戏本体」页回滚到与这批 Mod 兼容的版本后再加 Mod 运行。");
        }

        // ---------- 6c) 联机网络消息异常（收到无法识别的联机消息 / 反序列化失败） ----------
        // 典型日志：
        //   [ERROR] Received message with length 76 and first byte 66 that is not a valid message ID!
        //   at MegaCrit.Sts2.Core.Multiplayer.NetMessageBus.TryDeserializeMessage_Patch1(...)
        //   at MegaCrit.Sts2.Core.Multiplayer.Transport.Steam.SteamUtil.ProcessMessages(...)
        // 这是联机时收到对端发来的消息 ID 不认识（联机双方 Mod / 版本不一致，或联机同步类 Mod 的补丁不兼容），
        // 不是显卡 / 存档问题。
        bool netMessageIssue =
            Has(all, "not a valid message ID")
            || HasRx(all, @"Received message with length \d+ and first byte \d+")
            || (Has(all, "TryDeserializeMessage") && HasAny(all, "NetMessageBus", "NetClientGameService",
                    "NetServerGameService", "SteamUtil.ProcessMessages", "OnPacketReceived"));
        if (netMessageIssue)
        {
            var netCulprits = DetectCulpritMods(evidence);
            var culpritText = netCulprits.Count > 0 ? string.Join(" / ", netCulprits.Take(4)) : "";
            return Make(
                "联机网络消息异常：收到无法识别的联机消息（not a valid message ID）后崩溃",
                "这类错误通常出现在联机：收到对端发来的消息 ID 当前游戏 / Mod 不认识——最常见是联机双方 Mod 不一致或版本不一致（尤其是会同步数据的 Mod，如皮肤 / 联机同步类）。",
                culpritText.Length > 0
                    ? $"日志里出现报错的 Mod：{culpritText}。联机双方核对 Mod 列表与版本，把这些 Mod 两边都更新到同一版本（或两边都禁用）再试。"
                    : "联机双方核对 Mod 列表与版本：同一游戏本体版本、同一批 Mod 与相同版本。",
                "调用栈里的 _Patch1 说明有 Mod 在 TryDeserializeMessage / OnPacketReceived 上打了 Harmony 补丁：先禁用最近装的联机同步类 Mod，单机「加 Mod 运行」不崩就基本确定是联机同步问题。",
                "确认两边游戏本体与联机补丁（SteamFix）版本一致、Steam 都已登录；重启 Steam 与游戏再进一次联机。",
                "如果只有联机时崩、单机正常，和显卡 / 存档无关，不用重装本体。");
        }

        // ---------- 7) 类型加载失败 / 方法签名缺失 —— 最常见的「Mod 与游戏版本不兼容」 ----------
        if (all.Contains("Could not load type", StringComparison.OrdinalIgnoreCase)
            || all.Contains("TypeLoadException", StringComparison.OrdinalIgnoreCase)
            || all.Contains("MissingMethodException", StringComparison.OrdinalIgnoreCase)
            || all.Contains("MissingFieldException", StringComparison.OrdinalIgnoreCase)
            || all.Contains("AmbiguousMatchException", StringComparison.OrdinalIgnoreCase))
        {
            var who = suspects.Count > 0 ? string.Join(" / ", suspects.Take(4).Select(s => s + "（前置）")) : "前置库 Mod";
            var culpritMods = DetectCulpritMods(evidence);
            var culpritPart = culpritMods.Count > 0 ? "；日志点名：" + string.Join(" / ", culpritMods.Take(3)) : "";
            var suggestions = new List<string>
            {
                "这类崩溃几乎都是 Mod / 前置库按旧版游戏编译、新版游戏删改了类型或方法签名导致，和存档、显卡无关。"
            };
            if (suspects.Count > 0)
                suggestions.Add("优先更新上面点名的前置库（如 BaseLib / RitsuLib / JmcModLib 等）到支持当前游戏版本的版本；前置库不兼容会拖垮依赖它的所有 Mod。");
            if (culpritMods.Count > 0)
                suggestions.Add($"日志里点名的 {string.Join(" / ", culpritMods.Take(3))} 优先更新或禁用：如果原始错误是它报的类型 / 方法缺失，别只盯着前置库。");
            if (suspects.Count == 0 && culpritMods.Count == 0)
                suggestions.Add("如果原始错误里点名的是某个普通 Mod（不是前置库），优先更新或禁用它；前置库只是被依赖的库。");
            suggestions.Add("找不到新版时，可在「游戏本体」页回滚到与这批 Mod 兼容的版本后再加 Mod 运行。");
            suggestions.Add("若仍崩溃，在「游戏本体」页逐个禁用 Mod 来定位元凶（取消勾选即可移到 mods_disabled）；具体哪个 Mod 失败可展开下方原始错误查看。");
            suggestions.Add("更新 / 禁用后重启启动器再进游戏，确认崩溃不再出现。");
            return Make($"前置库 Mod 与当前游戏版本不兼容（{who}{culpritPart}）", suggestions.ToArray());
        }

        // ---------- 8) Mod 初始化异常 ----------
        if (all.Contains("runtime initialization did not complete", StringComparison.OrdinalIgnoreCase)
            || all.Contains("Exception thrown when calling mod initializer", StringComparison.OrdinalIgnoreCase)
            || (all.Contains("Exception", StringComparison.OrdinalIgnoreCase)
                && all.Contains("mod initializer", StringComparison.OrdinalIgnoreCase)))
        {
            var who = suspects.Count > 0 ? string.Join(" / ", suspects.Take(3).Select(s => s + "（前置）")) : "前置库 Mod";
            return Make(
                $"Mod 初始化失败（{who} 在游戏启动阶段抛异常）",
                "游戏启动时某个 Mod 的初始化代码报错，导致整个启动中止。",
                "逐个禁用 Mod 再启动，定位到具体是哪个 Mod（列表里取消勾选即可，会移到 mods_disabled）。",
                "确认该 Mod 的版本与当前游戏版本匹配；前置库缺失时先装对应前置。",
                "在「加载诊断」里可以看到每个 Mod 这次的加载结果与异常原因。");
        }

        // ---------- 9) Mod 清单 / 配置文件损坏（JSON 解析失败） ----------
        bool jsonBroken =
            (HasAny(all, "JsonException", "JsonReaderException", "JsonSerializationException",
                    "Unexpected character encountered", "Unexpected end of JSON", "JSON 解析", "解析失败")
             && HasAny(all, "manifest", "mod", "清单", "mods\\", "mods/"))
            || HasAny(all, "Failed to parse mod", "Error parsing mod", "invalid mod manifest", "malformed manifest");
        if (jsonBroken)
        {
            return Make(
                "Mod 清单 / 配置文件损坏（JSON 解析失败）",
                "重新下载并导入该 Mod；下载中断或被文本编辑器改坏都会让清单变成非法 JSON。",
                "打开 mods 下那个 Mod 目录，确认 <mod_id>.json 不是空文件、没有多余的逗号或中文引号。",
                "不确定是哪个 Mod 时，逐个禁用后再启动，能进说明被禁用的那个清单有问题。");
        }

        // ---------- 10) 存档损坏 / 读取失败 ----------
        bool saveBroken =
            HasAny(all, "InvalidDataException", "存档损坏", "save file is corrupt", "corrupted save", "Corrupt save")
            || (HasAny(all, "Unexpected end of JSON", "JsonException", "JsonReaderException")
                && HasAny(all, "save", "存档", "profile", "settings.save"));
        if (saveBroken)
        {
            return Make(
                "存档文件损坏或读取失败",
                "先用启动器「存档 / 用户数据备份」里的最近一份备份恢复（Mod 页或设置里能找到）。",
                "没有备份的话：到 %APPDATA%\\SlayTheSpire2 下把出问题的存档 / profile 目录改名留底，游戏会自动重建新存档。",
                "如果是刚装 / 卸载了某个 Mod 之后才坏档，先把那个 Mod 恢复原状再试。");
        }

        // ---------- 11) 缺前置 / 依赖声明问题 ----------
        bool depIssue =
            HasAny(all, "old-style dependencies", "does not declare min game version",
                    "MissingDependency", "missing dependency", "未找到前置", "缺少前置", "前置缺失")
            || HasRx(all, @"dependency\s+['""]?[\w.\-]+['""]?\s+(?:not found|is missing|required)")
            || HasRx(all, @"requires\s+(?:mod|dependency)\s+['""]?[\w.\-]+");
        if (depIssue)
        {
            return Make(
                "Mod 依赖不满足（缺少前置库，或依赖声明不完整）",
                "看原始错误里点名的前置库名称，先把它装上并启用（前置库必须在 mods 目录里）。",
                "更新这些 Mod 到支持新声明规范的版本，并补齐依赖的前置库。",
                "启动器 Mod 列表会标出「缺少前置 / 前置版本过低」，可据此逐个修复。");
        }

        // ---------- 12) 磁盘空间 / 写入权限 ----------
        bool fsIssue =
            HasAny(all, "There is not enough space", "No space left on device", "磁盘空间不足", "空间不足",
                    "UnauthorizedAccessException", "拒绝访问")
            || (Has(all, "Access to the path") && Has(all, "denied"));
        if (fsIssue)
        {
            return Make(
                "磁盘空间不足或没有写入权限",
                "清理游戏所在磁盘的空间（至少留出几个 GB），再启动。",
                "确认游戏目录不是只读：右键目录 → 属性，取消「只读」。",
                "以管理员身份运行启动器；杀毒软件可能拦截写入，把游戏目录加入白名单。");
        }

        // ---------- 13) 渲染驱动 / 显卡问题 ----------
        bool renderIssue =
            HasAny(all, "DXGI_ERROR_DEVICE_REMOVED", "DXGI_ERROR_DEVICE_HUNG", "DXGI_ERROR_DRIVER_INTERNAL_ERROR",
                    "VK_ERROR_", "D3D12 ERROR", "Failed to initialize Vulkan", "Failed to initialize OpenGL",
                    "Your video card", "device lost", "shader compilation failed")
            || HasRx(all, @"(vulkan|d3d12|opengl|gles3|renderingdevice|显卡|gpu)[^\n]{0,40}(fail|error|unsupported|not support|lost|crash|不支持|失败)");
        if (renderIssue)
        {
            return Make(
                "渲染驱动 / 显卡问题（D3D12 / Vulkan / OpenGL 初始化或设备丢失）",
                "在启动器「开始页 → 渲染驱动」换成 vulkan 或 opengl3 再启动，看能否绕过。",
                "更新显卡驱动；笔记本用户确认游戏跑在独显上而不是核显。",
                "关掉覆盖层 / 加速器 / 录屏 / 超频软件后再试。",
                "如果原版也这样，属于驱动 / 本体层，不是 Mod 的问题。");
        }

        // ---------- 14) Mod 冲突（重复 mod id / 重复加载） ----------
        bool textConflict =
            HasAny(all, "duplicate mod", "Duplicate mod id", "same mod id", "ModConflict",
                    "conflicts with another mod", "already registered", "重复的 Mod");
        if (textConflict)
        {
            return Make(
                "Mod 冲突：装了重复或互相冲突的 Mod",
                "在 Mod 列表里检查有没有同一个 Mod 装了两份（目录名不同、mod id 相同），删掉多余的那份。",
                "两个 Mod 改了同一处游戏代码也会冲突：逐个禁用定位到冲突的那一对。",
                "确认前置库只保留一个版本。");
        }

        // ---------- 15) 本体文件缺失 / 损坏 ----------
        bool gameFilesIssue =
            HasRx(all, @"release_info\.json[^\n]{0,30}(not found|missing|找不到|缺失|无法)")
            || HasRx(all, @"(SlayTheSpire2\.pck|Failed to load pck|Failed to load game data)[^\n]{0,30}(missing|not found|fail|corrupt|找不到|损坏)")
            || HasAny(all, "Failed to load game data");
        if (gameFilesIssue)
        {
            return Make(
                "游戏本体文件缺失或损坏（主程序 / 资源包 / release_info.json）",
                "到「游戏本体」页重新导入一次完整本体包（会自动备份旧文件，可回滚）。",
                "如果之前手动删过游戏目录里的文件，也建议重新导入恢复。",
                "导入前确认磁盘空间充足、杀软没有拦截写入。");
        }

        // ---------- 16) 启动器扫到重复 Mod（权威依据，放在兜底之前） ----------
        if (ctx.DuplicateMods != null && ctx.DuplicateMods.Count > 0)
        {
            return Make(
                "Mod 冲突：检测到重复的 Mod（同一个 mod id 有多份）—— " + string.Join("；", ctx.DuplicateMods.Take(3)),
                "在 Mod 列表里删掉多余的那一份，只保留一个版本。",
                "同一个 Mod 装了两份会让补丁重复打、类型重复注册，常见表现就是启动即崩。",
                "清理后再启动；如果仍崩，再看弹窗下方的原始错误。");
        }

        // ---------- 17) ModLoadReport 里是否有失败项（兜底：Sentry 无明文可用时） ----------
        // 只在本次运行写过日志时才读：旧日志里的加载失败与这次崩溃无关
        if (HasFreshGameLog(ctx))
        {
            try
            {
                var report = ModLoadLog.Read();
                if (report.Failed.Count > 0)
                {
                    var names = report.Failed.Select(f => f.Mod).Take(3);
                    return Make(
                        "Mod 加载失败导致游戏启动中止（" + string.Join(" / ", names) + "）",
                        "游戏日志显示有 Mod 加载失败，通常是版本不兼容或缺前置。",
                        "在「加载诊断」查看失败 Mod 的具体异常，逐个更新或禁用。",
                        "必要时回滚到与这批 Mod 兼容的游戏版本再试。");
                }
            }
            catch { /* 读不到日志就走兜底 */ }
        }

        // ---------- 18) 退出码映射（日志没留下可解析的错误时，用 NTSTATUS 兜底） ----------
        if (ctx.ExitCode is int code)
        {
            uint u = AsUInt(code);
            if (u == 0xC0000005)
            {
                bool freshLog = HasFreshGameLog(ctx);
                var wer = ctx.WerCrashes?.FirstOrDefault();
                var tips = new List<string>();

                // Windows 错误报告（事件日志）能给出「出错模块 + 偏移」：日志没写出来时这是最直接的线索
                if (wer != null && !string.IsNullOrEmpty(wer.ModuleName))
                {
                    string modName = wer.ModuleName;
                    string offText = FormatHexOffset(wer.FaultOffset);
                    bool selfFault = string.Equals(modName, "SlayTheSpire2.exe", StringComparison.OrdinalIgnoreCase);
                    string cause = "进程以 0xC0000005（访问冲突）退出"
                        + (freshLog ? "" : "，本次启动没写出新日志（启动阶段就崩了）")
                        + $"；Windows 错误报告：{modName}{offText} 处访问冲突";
                    if (selfFault)
                    {
                        tips.Add("崩溃发生在游戏主程序 SlayTheSpire2.exe 自身（不是某个 DLL），而且是启动几秒内就退出：这类崩溃常呈间歇性（可能连崩几次后又突然能进），可以先多试几次启动。");
                        tips.Add("装了联机补丁优先关掉对比：联机补丁（winmm.dll / SteamFix64.dll / Sts2NetFix.dll / direct64.dll）会注入游戏进程，最容易让主程序在启动阶段访问冲突。到「设置 → 联机补丁」点「一键关闭联机补丁」，再连续启动几次看是否还崩。");
                        tips.Add("换渲染驱动：开始页「渲染驱动」改成 vulkan 或 opengl3 再试；同时更新显卡驱动、重启电脑释放显卡 / Steam 状态。");
                        tips.Add("用「原版运行」对比；仍崩就重新导入本体包，或在「游戏本体」页回滚到其它版本。");
                        if (!freshLog)
                            tips.Add("如果刚启用 / 更新过 Mod，也可以先全部禁用再加 Mod 运行排除；但本次崩溃发生在主程序自身，和 Mod 无关的可能性更大。");
                    }
                    else
                    {
                        bool proxy = IsProxyModuleName(modName);
                        if (proxy)
                        {
                            tips.Add($"Windows 错误报告显示崩溃发生在 {modName}（联机补丁 / 代理 DLL）：到「设置 → 联机补丁」点「一键关闭联机补丁」，或把游戏目录里的 winmm.dll、SteamFix64.dll、Sts2NetFix.dll、direct64.dll 等移走再试。");
                            tips.Add("如果已经关了联机补丁仍崩：确认 data_sts2_windows_x86_64\\steam_api64.dll 是原版（可用 Steam 校验游戏文件，或在「游戏本体」页重新导入本体包）。");
                        }
                        else
                        {
                            tips.Add($"Windows 错误报告显示出错模块是 {modName}：它若是显卡驱动相关 DLL（如 nvwgf2umx.dll / amdvlk64.dll / d3d12.dll / igd12*.dll），更新显卡驱动并在开始页切换渲染驱动（vulkan / opengl3）再试。");
                            tips.Add($"若 {modName} 是某个 Mod 带进来的原生 DLL：在「Mod」页禁用对应 Mod 后再试。");
                        }
                        tips.Add("这类启动阶段崩溃常呈间歇性（可能连崩几次后又能正常进入），可以先多试几次启动；还崩就重启电脑 / 重启 Steam。");
                        tips.Add("用「原版运行」对比；仍崩就重新导入本体包。");
                    }
                    return Make(cause, tips.ToArray());
                }

                // 没有 WER 记录时退回原来的通用兜底
                tips.Add("先看是不是联机补丁 / 代理 DLL 导致的（游戏目录里的 winmm.dll、version.dll 等），把它们移走再试。");
                tips.Add("设置 → 内存：把内存上限改成「自动 / 关闭」。");
                tips.Add("用「原版运行」对比；仍崩就重新导入本体包并更新显卡驱动。");
                if (!freshLog)
                {
                    // 本次运行没写出日志（Godot 缓冲写入，启动几秒内崩掉就会丢日志）：按启动阶段崩溃排查
                    tips.Insert(0, "本次启动后游戏没来得及写日志就退出了（多半在启动阶段就崩）：先禁用最近启用 / 更新的 Mod（取消勾选即可），再逐个启用定位。");
                }
                return Make(
                    !freshLog
                        ? "进程以 0xC0000005（访问冲突）退出，而且本次启动没写出新日志（启动阶段就崩了）"
                        : "进程以 0xC0000005（访问冲突）退出，但日志里没留下可解析的错误",
                    tips.ToArray());
            }
            if (u == 0xC0000409)
                return Make(
                    "进程以 0xC0000409（栈缓冲溢出 / 快速失败）退出",
                    "常见于代理 DLL / 注入类补丁（破解补丁、联机补丁）与系统或其它软件冲突：先把游戏目录里的 winmm.dll、version.dll 等代理 DLL 移走。",
                    "关闭覆盖层 / 加速器 / 录屏类软件后再试。",
                    "更新显卡驱动；用「原版运行」对比确认是否与 Mod 有关。");
            if (u == 0xC00000FD)
                return Make(
                    "进程以 0xC00000FD（栈溢出）退出，但日志里没留下错误",
                    "多半是某个 Mod 的递归 / 循环调用：逐个禁用 Mod 定位。",
                    "如果刚更新了游戏版本，先回滚游戏版本或更新 Mod。");
            if (u == 0xC0000135 || u == 0xC0000142)
                return Make(
                    "进程启动即退出（0xC0000135 / 0xC0000142）：缺少运行库 DLL 或 DLL 初始化失败",
                    "确认游戏目录里 data_sts2_windows_x86_64 完整（重新导入本体包可恢复）。",
                    "安装 Visual C++ 2015-2022 x64 运行库后再试。",
                    "检查杀毒软件有没有隔离游戏目录里的 DLL。");
        }

        // ---------- 19) 无有效证据：通用排查建议 ----------
        if (ctx.Modded)
            return Make(
                "游戏加 Mod 运行时崩溃（未能提取到具体异常，建议按 Mod 兼容性排查）",
                "本次崩溃没有留下可解析的错误文本，先按最常见的 Mod 兼容性问题排查。",
                "用「原版运行」启动一次：若原版正常，基本可确定是某个 Mod 的问题。",
                "恢复加 Mod 运行后逐个禁用 Mod，定位出问题的那个。",
                "详细异常可在「设置 → 高级 → 内置日志 → 游戏日志 / 崩溃日志」查看。");

        return Make(
            "游戏运行时崩溃（原版模式，未能提取到具体异常）",
            "原版也会崩溃时，问题通常在本体文件、显卡驱动或系统运行库，而不是 Mod。",
            "到「游戏本体」页重新导入一次本体包，恢复被改动 / 损坏的文件。",
            "更新显卡驱动；在开始页切换渲染驱动（vulkan / opengl3）再试。",
            "详细异常可在「设置 → 高级 → 内置日志 → 游戏日志 / 崩溃日志」查看。");
    }

    /// <summary>证据行的信息量打分：越高越值得优先展示。</summary>
    private static int InfoScore(string line)
    {
        int score = 0;
        if (line.Contains("TypeLoadException", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (line.Contains("AmbiguousMatchException", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (line.Contains("Fatal error", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (line.Contains("SteamInternal_SteamAPI_Init", StringComparison.OrdinalIgnoreCase)) score += 5;
        if (line.Contains("OutOfMemoryException", StringComparison.OrdinalIgnoreCase)) score += 4;
        if (line.Contains("StackOverflowException", StringComparison.OrdinalIgnoreCase)) score += 4;
        if (line.Contains("DllNotFoundException", StringComparison.OrdinalIgnoreCase)) score += 4;
        if (line.Contains("0xC0000005", StringComparison.OrdinalIgnoreCase)) score += 3;
        if (line.Contains("--->", StringComparison.Ordinal)) score += 3;
        if (line.Contains("initialization did not complete", StringComparison.OrdinalIgnoreCase)) score += 3;
        if (line.Contains("Exception", StringComparison.OrdinalIgnoreCase)) score += 2;
        foreach (var lib in new[] { "BaseLib", "RitsuLib", "MomoLib", "Harmony", "Danmaku" })
            if (line.Contains(lib, StringComparison.OrdinalIgnoreCase)) { score += 2; break; }
        return score;
    }

    private static void AddUnique(List<string> list, string item)
    {
        if (string.IsNullOrWhiteSpace(item)) return;
        if (item.Length > 300) item = item[..300] + "…";
        if (!list.Any(x => string.Equals(x, item, StringComparison.OrdinalIgnoreCase)))
            list.Add(item);
    }
}
