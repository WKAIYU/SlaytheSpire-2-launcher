using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>游戏运行中记下的一条 Mod 改动（退出游戏后 / 下次启动时自动应用到磁盘）。</summary>
public sealed class PendingModOp
{
    public string Kind { get; set; } = "";        // enable | disable | delete | import
    public string DirName { get; set; } = "";     // enable / disable / delete：目标 Mod 目录名
    public string Source { get; set; } = "";      // import：暂存的源路径（压缩包 / 文件夹）
    public string DisplayName { get; set; } = "";
    public bool? Enable { get; set; }             // import：装好后是否启用；null=按默认 / 保留原状态
    public string SiteVersion { get; set; } = ""; // import：站点内容版本（装好后写入 ModSiteVersions）
    public string CoverUrl { get; set; } = "";    // import：头图地址（装好后缓存）
    public string Time { get; set; } = "";
}

public sealed class PendingApplyResult
{
    public int Applied { get; init; }
    public List<string> Failed { get; init; } = new();
    public bool Ok => Failed.Count == 0;
    public string Message { get; init; } = "";
}

/// <summary>
/// 「游戏运行中改 Mod，退出游戏后自动生效」的待生效队列。
/// 队列持久化在 launcher_pending_mods.json；游戏退出、启动器下次启动、下次启动游戏前都会自动 Apply。
/// 纯 System.IO（不依赖 WPF），方便测试。
/// </summary>
public static class PendingModService
{
    public const string KindEnable = "enable";
    public const string KindDisable = "disable";
    public const string KindDelete = "delete";
    public const string KindImport = "import";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static List<PendingModOp> Load()
    {
        try
        {
            if (File.Exists(Paths.PendingModsPath))
                return JsonSerializer.Deserialize<List<PendingModOp>>(File.ReadAllText(Paths.PendingModsPath), Options)
                       ?? new List<PendingModOp>();
        }
        catch (Exception ex) { Log.Write("读取待生效 Mod 改动失败: " + ex.Message); }
        return new List<PendingModOp>();
    }

    private static void Save(List<PendingModOp> ops)
    {
        try
        {
            if (ops.Count == 0)
            {
                if (File.Exists(Paths.PendingModsPath)) File.Delete(Paths.PendingModsPath);
                return;
            }
            File.WriteAllText(Paths.PendingModsPath, JsonSerializer.Serialize(ops, Options), new UTF8Encoding(false));
        }
        catch (Exception ex) { Log.Write("保存待生效 Mod 改动失败: " + ex.Message); }
    }

    public static bool HasPending => Load().Count > 0;

    private static bool SameDir(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Now() => DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

    // ===== 入队（游戏运行中调用）=====

    public static void EnqueueEnable(string dirName, bool enable, string displayName)
    {
        if (string.IsNullOrWhiteSpace(dirName)) return;
        var ops = Load();
        ops.RemoveAll(o => (o.Kind == KindEnable || o.Kind == KindDisable) && SameDir(o.DirName, dirName));
        if (ops.Any(o => o.Kind == KindDelete && SameDir(o.DirName, dirName))) { Save(ops); return; }
        ops.Add(new PendingModOp
        {
            Kind = enable ? KindEnable : KindDisable,
            DirName = dirName,
            DisplayName = displayName,
            Time = Now()
        });
        Save(ops);
    }

    public static void EnqueueDelete(string dirName, string displayName)
    {
        if (string.IsNullOrWhiteSpace(dirName)) return;
        var ops = Load();
        ops.RemoveAll(o => (o.Kind == KindEnable || o.Kind == KindDisable) && SameDir(o.DirName, dirName));
        if (!ops.Any(o => o.Kind == KindDelete && SameDir(o.DirName, dirName)))
            ops.Add(new PendingModOp { Kind = KindDelete, DirName = dirName, DisplayName = displayName, Time = Now() });
        Save(ops);
    }

    public static PendingModOp EnqueueImport(string source, string displayName, bool? enable,
        string siteVersion = "", string coverUrl = "")
    {
        var ops = Load();
        ops.RemoveAll(o => o.Kind == KindImport && string.Equals(o.Source, source, StringComparison.OrdinalIgnoreCase));
        var op = new PendingModOp
        {
            Kind = KindImport,
            Source = source,
            DisplayName = displayName,
            Enable = enable,
            SiteVersion = siteVersion ?? "",
            CoverUrl = coverUrl ?? "",
            Time = Now()
        };
        ops.Add(op);
        Save(ops);
        return op;
    }

    public static void SetImportEnable(string source, bool enable)
    {
        var ops = Load();
        var op = ops.FirstOrDefault(o => o.Kind == KindImport && string.Equals(o.Source, source, StringComparison.OrdinalIgnoreCase));
        if (op == null) return;
        op.Enable = enable;
        Save(ops);
    }

    public static void RemoveImport(string source)
    {
        var ops = Load();
        if (ops.RemoveAll(o => o.Kind == KindImport && string.Equals(o.Source, source, StringComparison.OrdinalIgnoreCase)) > 0)
            Save(ops);
        CleanupStaged(source);
    }

    /// <summary>撤销全部待生效改动（含清掉暂存的待安装文件）。</summary>
    public static void Clear()
    {
        Save(new List<PendingModOp>());
        try
        {
            if (Directory.Exists(StagingRoot)) Directory.Delete(StagingRoot, true);
        }
        catch (Exception ex) { Log.Write("清理待安装暂存目录失败: " + ex.Message); }
    }

    // ===== 暂存 =====

    /// <summary>
    /// 暂存目录：放在游戏根目录下（不能放 launcher_tools —— ImportService 拒绝导入启动器组件目录）。
    /// 该目录已加入 GamePackageService 的保留名单，导入本体 / 删除本体都不会动它。
    /// </summary>
    public static string StagingRoot => Path.Combine(Paths.Root, "launcher_pending_imports");

    /// <summary>把用户给的源（压缩包 / 文件夹 / 单文件）复制进暂存目录，退出游戏后即使原文件被移走也能装上。</summary>
    public static string StageImport(string sourcePath)
    {
        var name = Path.GetFileName(sourcePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name)) name = "mod";
        var dir = Path.Combine(StagingRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dest = Path.Combine(dir, name);
        if (Directory.Exists(sourcePath)) CopyTree(sourcePath, dest);
        else File.Copy(sourcePath, dest, true);
        return dest;
    }

    private static void CleanupStaged(string source)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            var full = Path.GetFullPath(source);
            var rootFull = Path.GetFullPath(StagingRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return; // 不是暂存文件，不动
            var parent = Path.GetDirectoryName(full);
            var rootNoSep = Path.GetFullPath(StagingRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (parent != null && !string.Equals(Path.GetFullPath(parent), rootNoSep, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(parent)) Directory.Delete(parent, true);
            }
            else if (Directory.Exists(full)) Directory.Delete(full, true);
            else if (File.Exists(full)) File.Delete(full);
        }
        catch (Exception ex) { Log.Write("清理暂存失败: " + ex.Message); }
    }

    private static void CopyTree(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var dir in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, dir)));
        foreach (var f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(dst, Path.GetRelativePath(src, f));
            var parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            File.Copy(f, target, true);
        }
    }

    // ===== 应用（游戏退出后 / 启动器启动时 / 启动游戏前）=====

    /// <summary>把队列里的改动按顺序真正写到磁盘。成功的移除；失败的留在队列里等下次重试。</summary>
    public static PendingApplyResult Apply()
    {
        var ops = Load();
        if (ops.Count == 0) return new PendingApplyResult { Message = "" };

        int applied = 0;
        var failed = new List<string>();
        var remaining = new List<PendingModOp>();
        foreach (var op in ops)
        {
            string? err = null;
            try
            {
                err = op.Kind switch
                {
                    KindEnable => ApplyToggle(op.DirName, true),
                    KindDisable => ApplyToggle(op.DirName, false),
                    KindDelete => ApplyDelete(op.DirName),
                    KindImport => ApplyImport(op),
                    _ => null
                };
            }
            catch (Exception ex) { err = ex.Message; }

            if (err == null) applied++;
            else
            {
                failed.Add(string.IsNullOrWhiteSpace(op.DisplayName) ? err : op.DisplayName + "：" + err);
                remaining.Add(op);
            }
        }
        Save(remaining);

        // 暂存目录空了就顺手删掉
        try
        {
            if (Directory.Exists(StagingRoot) && !Directory.EnumerateFileSystemEntries(StagingRoot).Any())
                Directory.Delete(StagingRoot);
        }
        catch { }

        string msg;
        if (applied > 0 && failed.Count == 0)
            msg = $"已应用 {applied} 项待生效的 Mod 改动。";
        else if (applied > 0)
            msg = $"已应用 {applied} 项待生效的 Mod 改动，{failed.Count} 项未能应用：{string.Join("；", failed.Take(3))}";
        else
            msg = $"有 {failed.Count} 项待生效的 Mod 改动未能应用：{string.Join("；", failed.Take(3))}";

        Log.Write("待生效 Mod 改动: " + msg);
        return new PendingApplyResult { Applied = applied, Failed = failed, Message = msg };
    }

    private static string? ApplyToggle(string dirName, bool enable)
    {
        if (string.IsNullOrWhiteSpace(dirName)) return null;
        var src = Path.Combine(enable ? Paths.DisabledDir : Paths.ModsDir, dirName);
        var dst = Path.Combine(enable ? Paths.ModsDir : Paths.DisabledDir, dirName);
        if (!Directory.Exists(src))
            return Directory.Exists(dst) ? null : "目录已不存在";
        Paths.EnsureDirs();
        var parent = Path.GetDirectoryName(dst);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        if (Directory.Exists(dst)) dst = PathSafety.UniquePath(dst);
        Directory.Move(src, dst);
        Log.Write($"待生效改动已应用：{(enable ? "启用" : "禁用")} {dirName}");
        return null;
    }

    private static string? ApplyDelete(string dirName)
    {
        if (string.IsNullOrWhiteSpace(dirName)) return null;
        foreach (var root in new[] { Paths.ModsDir, Paths.DisabledDir, Paths.TempModsDir })
        {
            var d = Path.Combine(root, dirName);
            if (!Directory.Exists(d)) continue;
            Directory.Delete(d, true);
            Log.Write($"待生效改动已应用：删除 {dirName} @ {root}");
        }
        return null;
    }

    private static string? ApplyImport(PendingModOp op)
    {
        if (string.IsNullOrWhiteSpace(op.Source) || (!File.Exists(op.Source) && !Directory.Exists(op.Source)))
            return "待安装的源文件已不存在";

        var before = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var beforeIds = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in ModScanner.Scan())
        {
            before.TryAdd(m.DirName, m.IsEnabled);
            if (!string.IsNullOrWhiteSpace(m.ModId)) beforeIds.TryAdd(m.ModId, m.IsEnabled);
        }

        var results = ImportService.Import(new[] { op.Source }, null);
        var ok = results.FirstOrDefault(r => r.Ok);
        if (string.IsNullOrEmpty(ok.Name))
            return results.FirstOrDefault().Message is { Length: > 0 } m ? m : "导入失败";

        var installedNow = ModScanner.Scan().FirstOrDefault(m => m.DirName == ok.Name);
        bool isUpdate = before.TryGetValue(ok.Name, out bool wasEnabled);
        if (!isUpdate && installedNow != null && !string.IsNullOrWhiteSpace(installedNow.ModId)
            && beforeIds.TryGetValue(installedNow.ModId, out bool byIdEnabled))
        {
            isUpdate = true;
            wasEnabled = byIdEnabled;
        }
        bool wantEnable = op.Enable
            ?? ImportService.ResolveDownloadedEnableState(isUpdate, wasEnabled, ConfigService.Load().DownloadEnableByDefault);
        if (installedNow != null && installedNow.IsEnabled != wantEnable)
            ModToggle.SetEnabled(installedNow, wantEnable);

        if (!string.IsNullOrWhiteSpace(op.SiteVersion))
        {
            try
            {
                var cfg = ConfigService.Load();
                cfg.ModSiteVersions ??= new Dictionary<string, string>();
                cfg.ModSiteVersions[ok.Name] = op.SiteVersion;
                ConfigService.Save(cfg);
            }
            catch (Exception ex) { Log.Write("记录站点内容版本失败: " + ex.Message); }
        }
        if (!string.IsNullOrWhiteSpace(op.CoverUrl))
            _ = ModIconService.SaveCoverFromUrlAsync(ok.Name, op.CoverUrl);

        Log.Write($"待生效改动已应用：导入 {op.Source} -> {ok.Name}（启用={wantEnable}）");
        CleanupStaged(op.Source);
        return null;
    }
}
