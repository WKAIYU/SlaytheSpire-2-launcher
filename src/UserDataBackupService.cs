using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

public sealed class UserDataBackupResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string Path { get; set; } = "";
    public List<string> Notes { get; set; } = new();
}

/// <summary>
/// 用户数据一键备份 / 恢复：把 mods、mods_disabled、launcher_config.json
/// 与存档快照打成单个 zip，随时可整体回滚。
///
/// 与 GamePackageService 的「本体文件备份」互不替代：
/// 本服务只碰用户资产，绝不删除或覆盖 SlayTheSpire2.exe / .pck / data_* 等本体文件。
/// 纯 System.IO + Compression，不依赖 WPF，测试工程可直接编译。
/// </summary>
public static class UserDataBackupService
{
    public const string ManifestName = "manifest.json";
    public const string Kind = "sts2_launcher_userdata";

    private const string ModsPrefix = "mods/";
    private const string DisabledPrefix = "mods_disabled/";
    private const string SavesPrefix = "saves/";
    private const string ConfigEntry = "launcher_config.json";

    /// <summary>备份存放目录（项目资料目录，不落在游戏根目录内）。</summary>
    public static string BackupRoot => GamePackageService.ResolveDataDir("sts2_launcher_userdata");

    /// <summary>存档根目录。可注入，便于测试时用沙箱目录，默认指向真实 %APPDATA%。</summary>
    public static string SavesRoot { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SlayTheSpire2", "steam");

    /// <summary>找到所有含 profile.save 的存档目录（每个 SteamID 一个）。</summary>
    public static List<string> FindSaveDirs()
    {
        var list = new List<string>();
        try
        {
            if (!Directory.Exists(SavesRoot)) return list;
            foreach (var dir in Directory.EnumerateDirectories(SavesRoot))
                if (File.Exists(Path.Combine(dir, "profile.save"))) list.Add(dir);
        }
        catch (Exception ex) { Log.Write("枚举存档目录失败: " + ex.Message); }
        return list;
    }

    private static UserDataBackupResult Fail(UserDataBackupResult r, string message)
    {
        r.Ok = false;
        r.Message = message;
        Log.Write("用户数据备份: " + message);
        return r;
    }

    /// <summary>把当前 mods / mods_disabled / 配置 / 存档整体导出成一个 zip。</summary>
    public static UserDataBackupResult Export()
    {
        var r = new UserDataBackupResult();
        try
        {
            Directory.CreateDirectory(BackupRoot);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var zipPath = Path.Combine(BackupRoot, $"用户数据_{stamp}.zip");
            for (int i = 2; File.Exists(zipPath); i++)
                zipPath = Path.Combine(BackupRoot, $"用户数据_{stamp}_{i}.zip");

            int modFiles = 0, saveFiles = 0;
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                foreach (var (dir, prefix) in new[]
                         {
                             (Paths.ModsDir, ModsPrefix),
                             (Paths.DisabledDir, DisabledPrefix)
                         })
                {
                    if (!Directory.Exists(dir)) continue;
                    foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(dir, f).Replace('\\', '/');
                        archive.CreateEntryFromFile(f, prefix + rel, CompressionLevel.Optimal);
                        modFiles++;
                    }
                }

                bool hasConfig = File.Exists(Paths.ConfigPath);
                if (hasConfig)
                    archive.CreateEntryFromFile(Paths.ConfigPath, ConfigEntry, CompressionLevel.Optimal);

                foreach (var saveDir in FindSaveDirs())
                {
                    var id = Path.GetFileName(saveDir);
                    foreach (var f in Directory.EnumerateFiles(saveDir, "*", SearchOption.AllDirectories))
                    {
                        var rel = Path.GetRelativePath(saveDir, f).Replace('\\', '/');
                        archive.CreateEntryFromFile(f, SavesPrefix + id + "/" + rel,
                            CompressionLevel.Optimal);
                        saveFiles++;
                    }
                }

                var manifest = new
                {
                    kind = Kind,
                    schema = 1,
                    created = DateTime.Now.ToString("o"),
                    modFiles,
                    saveFiles,
                    hasConfig
                };
                using var writer = new StreamWriter(
                    archive.CreateEntry(ManifestName).Open(), new UTF8Encoding(false));
                writer.Write(JsonSerializer.Serialize(manifest));
            }

            r.Ok = true;
            r.Path = zipPath;
            r.Message = $"备份完成：{zipPath}";
            r.Notes.Add($"Mod 文件 {modFiles} 个　·　存档文件 {saveFiles} 个　·　配置 {(File.Exists(Paths.ConfigPath) ? "已包含" : "缺失")}");
            Log.Write(r.Message);
            return r;
        }
        catch (Exception ex)
        {
            Log.Write("导出用户数据失败: " + ex);
            return Fail(r, "导出失败：" + ex.Message);
        }
    }

    /// <summary>判断一个 zip 是不是本服务生成的备份包。</summary>
    public static bool IsBackup(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry(ManifestName);
            if (entry == null) return false;
            using var reader = new StreamReader(entry.Open());
            using var doc = JsonDocument.Parse(reader.ReadToEnd());
            return doc.RootElement.TryGetProperty("kind", out var k) && k.GetString() == Kind;
        }
        catch { return false; }
    }

    public static List<string> ListBackups()
    {
        var list = new List<string>();
        try
        {
            if (!Directory.Exists(BackupRoot)) return list;
            foreach (var f in Directory.EnumerateFiles(BackupRoot, "*.zip"))
                if (IsBackup(f)) list.Add(f);
            list.Sort((a, b) => File.GetLastWriteTimeUtc(b).CompareTo(File.GetLastWriteTimeUtc(a)));
        }
        catch (Exception ex) { Log.Write("列出用户数据备份失败: " + ex.Message); }
        return list;
    }

    /// <summary>
    /// 从备份包恢复。恢复前会自动再导出一份当前状态，便于二次回退。
    /// includeSaves=false 时只恢复 Mod 与配置，存档保持原样。
    /// </summary>
    public static UserDataBackupResult Restore(string zipPath, bool includeSaves = true)
    {
        var r = new UserDataBackupResult();
        if (!File.Exists(zipPath)) return Fail(r, "找不到备份文件：" + zipPath);
        if (!IsBackup(zipPath)) return Fail(r, "这不是启动器用户数据备份包。");

        // 逐条校验，杜绝路径穿越与陌生条目
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var e in zip.Entries)
            {
                var name = e.FullName.Replace('\\', '/');
                if (name.EndsWith('/') || name == ManifestName) continue;
                bool known = name.StartsWith(ModsPrefix, StringComparison.Ordinal)
                             || name.StartsWith(DisabledPrefix, StringComparison.Ordinal)
                             || name.StartsWith(SavesPrefix, StringComparison.Ordinal)
                             || name == ConfigEntry;
                if (!known) return Fail(r, "备份包里有不认识的条目：" + name);
                if (!PathSafety.IsSafeRelative(Paths.Root, name))
                    return Fail(r, "备份包路径不安全：" + name);
            }
        }
        catch (Exception ex) { return Fail(r, "备份包无法读取：" + ex.Message); }

        // 恢复前留一份当前状态
        try
        {
            var pre = Export();
            if (pre.Ok) r.Notes.Add("恢复前的当前状态已另存：" + pre.Path);
            else r.Notes.Add("警告：恢复前自动备份失败（" + pre.Message + "）");
        }
        catch (Exception ex) { r.Notes.Add("警告：恢复前自动备份异常（" + ex.Message + "）"); }

        try
        {
            using var zip = ZipFile.OpenRead(zipPath);

            // 只清空这两个用户目录；本体文件一个都不碰
            foreach (var dir in new[] { Paths.ModsDir, Paths.DisabledDir })
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(Paths.ModsDir);
            Directory.CreateDirectory(Paths.DisabledDir);

            int restored = 0;
            foreach (var e in zip.Entries)
            {
                var name = e.FullName.Replace('\\', '/');
                if (name.EndsWith('/') || name == ManifestName) continue;

                string target;
                if (name.StartsWith(ModsPrefix, StringComparison.Ordinal))
                    target = Path.Combine(Paths.ModsDir, name[ModsPrefix.Length..]);
                else if (name.StartsWith(DisabledPrefix, StringComparison.Ordinal))
                    target = Path.Combine(Paths.DisabledDir, name[DisabledPrefix.Length..]);
                else if (name == ConfigEntry)
                    target = Paths.ConfigPath;
                else if (name.StartsWith(SavesPrefix, StringComparison.Ordinal))
                {
                    if (!includeSaves) continue;
                    target = Path.Combine(SavesRoot, name[SavesPrefix.Length..]);
                }
                else continue;

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                e.ExtractToFile(target, true);
                restored++;
            }

            r.Ok = true;
            r.Path = zipPath;
            r.Message = $"已从备份恢复 {restored} 个文件。";
            r.Notes.Add(includeSaves
                ? "覆盖范围：mods / mods_disabled / launcher_config.json / 存档；游戏本体文件未改动。"
                : "覆盖范围：mods / mods_disabled / launcher_config.json；存档与游戏本体文件未改动。");
            Log.Write(r.Message + " <- " + zipPath);
            return r;
        }
        catch (Exception ex)
        {
            Log.Write("恢复用户数据失败: " + ex);
            return Fail(r, "恢复失败：" + ex.Message);
        }
    }
}
