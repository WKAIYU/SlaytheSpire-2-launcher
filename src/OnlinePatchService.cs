using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

public enum OnlinePatchState
{
    /// <summary>没有联机补丁文件。</summary>
    Disabled,
    /// <summary>内置版本（6 个文件哈希全部对得上）。</summary>
    Enabled,
    /// <summary>有补丁文件但不是内置版本（旧版 / 别的来源）。</summary>
    Outdated
}

public sealed class OnlinePatchStatus
{
    public OnlinePatchState State { get; init; }
    public string Text { get; init; } = "";
    /// <summary>游戏目录里没有 SlayTheSpire2.exe（还没导入本体包）。</summary>
    public bool NoGame { get; init; }
    public List<string> Missing { get; init; } = new();
}

public sealed class OnlinePatchResult
{
    public bool Ok { get; init; }
    public string Message { get; init; } = "";
    public string? BackupDir { get; init; }
}

/// <summary>
/// 联机补丁（SteamFix 新版，兼容 2026-12-16 Steam 稳定版 1797451042）的一键启用 / 关闭。
///
/// 补丁文件随启动器一起打包（嵌入资源），启用时写到游戏根目录；
/// 关闭时把补丁自己的代理文件移除（先备份到游戏目录同级的 sts2_launcher_backup），
/// data_sts2_windows_x86_64\steam_api64.dll 是 Valve 原版，开关都不动它。
/// 纯文件逻辑，不依赖 WPF，方便测试。
/// </summary>
public static class OnlinePatchService
{
    public sealed record PatchFile(string RelativePath, string ResourceName, string Sha256);

    /// <summary>随包内置的补丁文件（路径相对游戏根目录）。哈希与补丁包 SHA256SUMS.txt 一致。</summary>
    public static readonly IReadOnlyList<PatchFile> Files = new[]
    {
        new PatchFile("winmm.dll", "onlinepatch/winmm.dll",
            "8c6649fb8f73ee2af7eb6b32b134e44ed5c506cc6d843b250efb515615d3548a"),
        new PatchFile("winmm.txt", "onlinepatch/winmm.txt",
            "6b2a1658c6b1604f0d321afd1b3f50356bfd25b9a261abf20eb4155dda045160"),
        new PatchFile("SteamFix64.dll", "onlinepatch/SteamFix64.dll",
            "f1cccf1e67f6e442fb7612008dbdb3143c0132f6d8656a700e1bc4bcda6fda1a"),
        new PatchFile("SteamFix.ini", "onlinepatch/SteamFix.ini",
            "8fa71b58fa20d57bd04df217b03217c717b252be96bda2d5e800ae67536741dd"),
        new PatchFile("Sts2NetFix.dll", "onlinepatch/Sts2NetFix.dll",
            "8dabd87b7b0e7006232753b22face0fe5c8ced13ca557360574ec17da0c64c43"),
        new PatchFile("data_sts2_windows_x86_64/steam_api64.dll",
            "onlinepatch/data_sts2_windows_x86_64/steam_api64.dll",
            "1add7f151fa644870a735ae86e68d1f019f296130d8e7c0a7ed3ecc7482dccbc"),
    };

    /// <summary>
    /// 关闭补丁时要清掉的文件（相对游戏根目录）。
    /// 含旧版补丁的 direct64.dll —— 新版 winmm.txt 不再加载它，但留在根目录容易混淆，一并收走。
    /// </summary>
    public static readonly string[] PatchOwnedFiles =
    {
        "winmm.dll", "winmm.txt", "SteamFix64.dll", "SteamFix.ini", "Sts2NetFix.dll", "direct64.dll"
    };

    /// <summary>测试用：替换嵌入资源的读取方式（默认从启动器程序集读）。</summary>
    internal static Func<string, Stream?>? OpenResourceOverride { get; set; }

    private static Stream? OpenEmbedded(string name)
        => Assembly.GetExecutingAssembly().GetManifestResourceStream(name);

    /// <summary>游戏目录里是否有本体（SlayTheSpire2.exe）。没有本体时启用补丁只会把文件散落进空目录。</summary>
    public static bool GamePresent(string? root = null)
        => File.Exists(Path.Combine(root ?? Paths.Root, "SlayTheSpire2.exe"));

    // ===== 状态 =====

    public static OnlinePatchStatus GetStatus(string? root = null)
    {
        root ??= Paths.Root;
        bool noGame = !GamePresent(root);
        int ok = 0;
        var missing = new List<string>();
        foreach (var f in Files)
        {
            var p = Path.Combine(root, f.RelativePath);
            if (File.Exists(p) && HashEquals(p, f.Sha256)) ok++;
            else missing.Add(f.RelativePath);
        }

        if (ok == Files.Count)
            return new OnlinePatchStatus { State = OnlinePatchState.Enabled, Text = "已启用（内置新版）", NoGame = noGame };

        bool anyPatch = PatchOwnedFiles.Any(n => File.Exists(Path.Combine(root, n)));
        if (anyPatch)
            return new OnlinePatchStatus
            {
                State = OnlinePatchState.Outdated,
                Text = "检测到旧版 / 其它来源的联机补丁",
                NoGame = noGame,
                Missing = missing
            };

        return new OnlinePatchStatus { State = OnlinePatchState.Disabled, Text = "未启用", NoGame = noGame, Missing = missing };
    }

    // ===== 启用 =====

    /// <summary>一键启用：把内置补丁文件写进游戏目录（覆盖前先备份）。未安装本体时拒绝，不写任何文件。</summary>
    public static OnlinePatchResult Enable(string? root = null, Func<string, Stream?>? open = null)
    {
        root ??= Paths.Root;
        open ??= OpenResourceOverride ?? OpenEmbedded;

        if (!GamePresent(root))
            return Fail("未检测到游戏本体（缺少 SlayTheSpire2.exe），无法启用联机补丁。请先到「游戏本体」页导入本体包，或把启动器放到游戏根目录后再试。");

        // 先把资源全部读出来：缺任何一个就整个不写，避免写一半留下残缺补丁
        var payload = new List<(PatchFile File, byte[] Data)>();
        foreach (var f in Files)
        {
            try
            {
                using var s = open(f.ResourceName);
                if (s == null)
                    return Fail("启动器内置的补丁文件缺失：" + f.ResourceName + "（安装包可能不完整）");
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                payload.Add((f, ms.ToArray()));
            }
            catch (Exception ex)
            {
                return Fail("读取内置补丁文件失败：" + f.RelativePath + "：" + ex.Message);
            }
        }

        // 备份将被覆盖 / 被收走的现有文件
        string? backup = null;
        try
        {
            var toBackup = Files.Select(f => f.RelativePath)
                .Concat(PatchOwnedFiles)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(rel => File.Exists(Path.Combine(root, rel)))
                .ToList();
            if (toBackup.Count > 0)
            {
                backup = Path.Combine(BackupRootFor(root),
                    "online_patch_on_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
                foreach (var rel in toBackup)
                {
                    var dst = Path.Combine(backup, rel);
                    var dir = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    File.Copy(Path.Combine(root, rel), dst, true);
                }
            }
        }
        catch (Exception ex)
        {
            return Fail("备份原有文件失败（游戏目录是否被占用？）：" + ex.Message);
        }

        try
        {
            foreach (var (f, data) in payload)
            {
                var dst = Path.Combine(root, f.RelativePath);
                var dir = Path.GetDirectoryName(dst);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllBytes(dst, data);
            }
        }
        catch (Exception ex)
        {
            return Fail("写入补丁文件失败（请先退出游戏，并检查杀毒软件是否拦截）：" + ex.Message);
        }

        Log.Write("联机补丁: 已启用（内置新版）" + (backup != null ? "，旧文件备份在 " + backup : ""));
        return new OnlinePatchResult
        {
            Ok = true,
            BackupDir = backup,
            Message = "已启用联机补丁（6 个文件已写入游戏目录）。启动 Steam 并登录后，用「加 Mod 运行」或「原版运行」启动游戏即可联机。"
        };
    }

    // ===== 关闭 =====

    /// <summary>一键关闭：移除补丁的代理文件（先备份），游戏回到不打补丁的离线状态。</summary>
    public static OnlinePatchResult Disable(string? root = null)
    {
        root ??= Paths.Root;
        var existing = PatchOwnedFiles.Where(n => File.Exists(Path.Combine(root, n))).ToList();
        if (existing.Count == 0)
        {
            return new OnlinePatchResult { Ok = true, Message = "当前没有启用联机补丁，无需关闭。" };
        }

        string? backup = null;
        try
        {
            backup = Path.Combine(BackupRootFor(root),
                "online_patch_off_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            foreach (var rel in existing)
            {
                var dst = Path.Combine(backup, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(Path.Combine(root, rel), dst, true);
            }
        }
        catch (Exception ex)
        {
            return Fail("备份补丁文件失败（游戏目录是否被占用？）：" + ex.Message);
        }

        try
        {
            foreach (var rel in existing)
                File.Delete(Path.Combine(root, rel));
        }
        catch (Exception ex)
        {
            return Fail("删除补丁文件失败（请先退出游戏与 Steam，并检查杀毒软件是否拦截）：" + ex.Message);
        }

        Log.Write("联机补丁: 已关闭，移除了 " + string.Join("、", existing) + "，备份在 " + backup);
        return new OnlinePatchResult
        {
            Ok = true,
            BackupDir = backup,
            Message = "已关闭联机补丁：已移除 winmm.dll / SteamFix / Sts2NetFix 等代理文件，游戏回到离线单机状态。"
        };
    }

    // ===== 工具 =====

    /// <summary>备份根目录：正式运行时和本体备份同一个位置；传了自定义 root（测试）时放在它旁边。</summary>
    private static string BackupRootFor(string root)
    {
        var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var real = Path.GetFullPath(Paths.Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.Equals(full, real, StringComparison.OrdinalIgnoreCase)) return GamePackageService.BackupRoot;
        var parent = Path.GetDirectoryName(full) ?? full;
        return Path.Combine(parent, "sts2_launcher_backup");
    }

    private static bool HashEquals(string path, string expected)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var hash = SHA256.HashData(fs);
            return Convert.ToHexString(hash).Equals(expected, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static OnlinePatchResult Fail(string msg)
    {
        Log.Write("联机补丁: " + msg);
        return new OnlinePatchResult { Ok = false, Message = msg };
    }
}
