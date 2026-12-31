using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>游戏本体包（zip / rar / 7z）的信息与版本。</summary>
public sealed class GamePackageInfo
{
    public string Version { get; set; } = "";
    public string Commit { get; set; } = "";
    public string Date { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string RootPrefix { get; set; } = "";
    public int FileCount { get; set; }
}

public sealed class GameInstallResult
{
    public bool Ok { get; set; }
    public string Message { get; set; } = "";
    public string CurrentVersion { get; set; } = "";
    public string NewVersion { get; set; } = "";
    public bool IsUpgrade { get; set; }
    public bool IsDowngrade { get; set; }
    public bool SameVersion { get; set; }
    public string BackupDir { get; set; } = "";
    public int ReplacedFiles { get; set; }
    public int RemovedFiles { get; set; }
    public List<string> Notes { get; set; } = new();

    /// <summary>本次安装新增的文件（相对游戏根），回滚时据此精确删除。</summary>
    public List<string> AddedFiles { get; set; } = new();
}

/// <summary>本体导入进度：阶段名 + 0~100 百分比（-1 表示不确定进度）+ 可选明细。</summary>
public sealed class GameInstallProgress
{
    public string Stage { get; set; } = "";
    public double Percent { get; set; } = -1;
    public string Detail { get; set; } = "";
}

/// <summary>
/// 导入游戏本体 zip：解压 → 校验 → 版本比对 → 备份 → 覆盖安装。
/// 原则：
///   1. 绝不破坏用户已有数据 —— mods / mods_disabled / 启动器自身文件 / 存档目录全部保留；
///   2. 安装前一定备份被覆盖的旧文件，可一键回滚；
///   3. 只信任包内 release_info.json 声明的版本，不猜测。
/// </summary>
public static class GamePackageService
{
    /// <summary>属于启动器/用户资产，安装本体时必须保留。</summary>
    private static readonly string[] PreserveNames =
    {
        "mods", "mods_disabled", "launcher_tools", "mods__sts2launcher_tmp",
        "Sts2Launcher.exe", "launcher_config.json", "launcher_state.json", "launcher.log",
        "启动器使用说明.txt", "启动器_长期计划.md", "首次使用.txt",
        "launcher_pending_imports", "launcher_pending_mods.json"
    };

    /// <summary>
    /// 绿色版 Steam 模拟器相关文件：跨版本保留，不用包内的覆盖。
    /// 不同包带的模拟器不同（Goldberg 等），且模拟器初始化依赖本机环境，
    /// 实测用包内版本覆盖已知好用的模拟器会导致游戏起不来（0x8007045A）。
    /// </summary>
    private static readonly string[] PreserveEmuFiles =
    {
        "steam_api64.dll", "steam_api64.rne", "steam_api64.dll.bak", "steam_api64.xdg",
        "steam_emu.ini", "steam_appid.txt", "steam_settings"
    };

    /// <summary>
    /// 备份根目录：放在游戏目录的同级（父目录）下，绝不放进游戏目录内部。
    /// 放进内部会被「清理旧版本残留文件」当成游戏文件删掉，备份就丢了。
    /// </summary>
    public static string BackupRoot => ResolveDataDir("sts2_launcher_backup");

    /// <summary>
    /// 解析「项目根下的资料目录」。文件夹整理后这些目录被收进 _开发资料\，
    /// 这里按「新布局优先、旧布局兼容」多候选探测，避免一键回滚 / 存档快照断链。
    /// 纯 System.IO —— 本文件同时被无 WPF 的测试工程编译。
    /// </summary>
    internal static string ResolveDataDir(string name)
    {
        var parent = Path.GetDirectoryName(Paths.Root) ?? Paths.Root;
        var candidates = new[]
        {
            Path.Combine(parent, "_开发资料", name),   // 整理后的新布局
            Path.Combine(parent, name)                // 旧布局 / 换机后放在顶层
        };
        foreach (var c in candidates)
            if (Directory.Exists(c)) return c;
        return candidates[0];   // 都不存在时按新布局创建，避免在顶层乱建空目录
    }

    public static string BackupDirFor(string version)
    {
        var safe = string.Join("_", (version ?? "unknown").Split(Path.GetInvalidFileNameChars()));
        return Path.Combine(BackupRoot, safe.Length == 0 ? "unknown" : safe);
    }

    /// <summary>判断压缩包是否像游戏本体包：必须含 SlayTheSpire2.exe 与 release_info.json。</summary>
    public static bool LooksLikeGamePackage(string archivePath)
    {
        try
        {
            var names = ListArchiveEntries(archivePath);
            return names.Any(n => n.EndsWith("/SlayTheSpire2.exe", StringComparison.OrdinalIgnoreCase))
                && names.Any(n => n.EndsWith("/release_info.json", StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    private static List<string> ListArchiveEntries(string archivePath)
    {
        var ext = Path.GetExtension(archivePath).ToLowerInvariant();
        if (ext == ".zip")
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(archivePath);
            return zip.Entries.Select(e => e.FullName).ToList();
        }
        // rar / 7z 交给 7z 列出
        var psi = new ProcessStartInfo
        {
            FileName = Paths.SevenZipExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("l");
        psi.ArgumentList.Add("-slt");
        psi.ArgumentList.Add("--");
        psi.ArgumentList.Add(archivePath);
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 7z.exe");
        string stdout = proc.StandardOutput.ReadToEnd();
        proc.StandardError.ReadToEnd();
        proc.WaitForExit(120_000);
        var list = new List<string>();
        foreach (var line in stdout.Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith("Path = ", StringComparison.Ordinal)) list.Add(t[7..]);
        }
        return list;
    }

    /// <summary>解压到暂存目录，返回其中的本体根目录（含 SlayTheSpire2.exe 的那层）。</summary>
    private static (string StagingRoot, string PackageRoot) ExtractToStaging(string archivePath, string staging)
    {
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);

        var ext = Path.GetExtension(archivePath).ToLowerInvariant();
        if (ext == ".zip")
            System.IO.Compression.ZipFile.ExtractToDirectory(archivePath, staging);
        else
            SevenZipService.Extract(archivePath, staging);

        // 本体包通常多一层目录；递归找含 exe 的那一层
        var exe = Directory.EnumerateFiles(staging, "SlayTheSpire2.exe", SearchOption.AllDirectories)
                             .FirstOrDefault();
        if (exe == null) throw new InvalidOperationException("解压后找不到 SlayTheSpire2.exe，这个包可能不是游戏本体。");

        var root = Path.GetDirectoryName(exe)!;
        return (staging, root);
    }

    /// <summary>读取包内 release_info.json 的版本信息。</summary>
    public static GamePackageInfo ReadPackageInfo(string packageRoot)
    {
        var info = new GamePackageInfo();
        var release = Path.Combine(packageRoot, "release_info.json");
        if (File.Exists(release))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(release));
                var root = doc.RootElement;
                info.Version = GetStr(root, "version");
                info.Commit = GetStr(root, "commit");
                info.Date = GetStr(root, "date");
            }
            catch (Exception ex) { Log.Write("解析包内 release_info.json 失败: " + ex.Message); }
        }
        info.ExeName = Path.Combine(packageRoot, "SlayTheSpire2.exe");
        info.FileCount = Directory.GetFiles(packageRoot, "*", SearchOption.AllDirectories).Length;
        return info;
    }

    private static string GetStr(JsonElement el, string name)
        => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    /// <summary>
    /// 比较两个语义化版本号（形如 v0.111.0 / 0.107.1 / v1.107.1）。
    /// 返回 &gt;0 表示 a 更新。
    /// 注意：发行包名常用 v1.107.1，而包内 release_info.json 写的是 v0.107.1，
    /// 二者指同一版本 —— 因此主版本号 0 与 1 视为等价，只比较「次版本.补丁」两段。
    /// </summary>
    public static int CompareVersions(string a, string b)
    {
        // 返回 (次版本, 补丁号)；不足的段补 0
        static (int Minor, int Patch) Parse(string s)
        {
            s = s.Trim().TrimStart('v', 'V');
            var main = s.Split('-')[0].Split('.');
            var nums = new int[3];
            for (int i = 0; i < main.Length && i < 3; i++)
                nums[i] = int.TryParse(main[i].Trim(), out var n) ? n : 0;

            // nums[0] 是主版本（0 或 1），忽略；nums[1] 次版本；nums[2] 补丁
            return (nums[1], nums[2]);
        }

        var x = Parse(a);
        var y = Parse(b);
        if (x.Minor != y.Minor) return x.Minor.CompareTo(y.Minor);
        return x.Patch.CompareTo(y.Patch);
    }

    /// <summary>
    /// 执行安装。staging 为已解压的暂存目录（可为 null，函数内部自行解压）。
    /// </summary>
    /// <summary>导入游戏本体压缩包（zip / rar / 7z）：解压 → 校验 → 版本比对 → 备份 → 覆盖安装。</summary>
    public static GameInstallResult Install(string archivePath, out GamePackageInfo package)
    {
        var r = Install(archivePath, null);
        package = r.Package;
        return r.Result;
    }

    /// <summary>带进度的导入（供 UI 后台线程调用）。</summary>
    public static (GameInstallResult Result, GamePackageInfo Package) Install(
        string archivePath, IProgress<GameInstallProgress>? progress)
    {
        var package = new GamePackageInfo();
        string? staging = null;
        try
        {
            var ext = Path.GetExtension(archivePath).ToLowerInvariant();
            bool zip = ext == ".zip";
            if (!zip && !File.Exists(Paths.SevenZipExe))
                return (Fail(new GameInstallResult(),
                    "要导入 rar / 7z 本体包，需要 launcher_tools\\7z.exe，但它不存在。"), package);

            progress?.Report(new GameInstallProgress { Stage = "正在解压本体包…", Percent = -1 });
            staging = Path.Combine(Path.GetTempPath(), "sts2_pkg_" + Guid.NewGuid().ToString("N")[..10]);
            var (_, packageRoot) = ExtractToStaging(archivePath, staging);
            var result = InstallFromPackageRoot(packageRoot, progress, out package);
            return (result, package);
        }
        catch (Exception ex)
        {
            Log.Write("导入本体失败: " + ex);
            return (Fail(new GameInstallResult(), "导入失败：" + ex.Message), package);
        }
        finally
        {
            if (staging != null && Directory.Exists(staging))
            {
                try { Directory.Delete(staging, true); } catch { }
            }
        }
    }

    /// <summary>
    /// 从「已解压的本体根目录 / 直接拖入的文件夹」安装：校验（含 SlayTheSpire2.exe）→ 版本比对 → 备份 → 覆盖安装。
    /// 与压缩包导入共用同一套备份与覆盖逻辑，只是省去解压这一步。
    /// </summary>
    public static GameInstallResult InstallFromFolder(string folderPath, out GamePackageInfo package)
    {
        var r = InstallFromFolder(folderPath, null);
        package = r.Package;
        return r.Result;
    }

    /// <summary>带进度的从文件夹导入。</summary>
    public static (GameInstallResult Result, GamePackageInfo Package) InstallFromFolder(
        string folderPath, IProgress<GameInstallProgress>? progress)
    {
        var package = new GamePackageInfo();
        try
        {
            var exe = Directory.EnumerateFiles(folderPath, "SlayTheSpire2.exe", SearchOption.AllDirectories)
                                 .FirstOrDefault();
            if (exe == null)
                return (Fail(new GameInstallResult(),
                    "拖入的文件夹里找不到 SlayTheSpire2.exe，不能当作游戏本体导入。"), package);

            // 防止把游戏目录自身（或其子目录）再导入一遍，造成自我覆盖 / 无限递归
            var normFolder = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar);
            var normRoot = Path.GetFullPath(Paths.Root).TrimEnd(Path.DirectorySeparatorChar);
            if (string.Equals(normFolder, normRoot, StringComparison.OrdinalIgnoreCase)
                || normFolder.StartsWith(normRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return (Fail(new GameInstallResult(),
                    "不能把游戏目录自身拖进来导入，请选择别的本体包。"), package);

            var root = Path.GetDirectoryName(exe)!;
            var result = InstallFromPackageRoot(root, progress, out package);
            return (result, package);
        }
        catch (Exception ex)
        {
            Log.Write("从文件夹导入本体失败: " + ex);
            return (Fail(new GameInstallResult(), "从文件夹导入失败：" + ex.Message), package);
        }
    }

    /// <summary>核心安装逻辑：包根目录已确定，做版本比对 → 备份 → 覆盖安装。</summary>
    private static GameInstallResult InstallFromPackageRoot(
        string packageRoot, IProgress<GameInstallProgress>? progress, out GamePackageInfo package)
    {
        var result = new GameInstallResult();
        package = new GamePackageInfo();
        try
        {
            result.CurrentVersion = Models.GameInfo.Version;

            package = ReadPackageInfo(packageRoot);

            if (string.IsNullOrWhiteSpace(package.Version))
                result.Notes.Add("包内没有可读的版本号（release_info.json 缺失或格式异常），将按「未知版本」处理。");

            int cmp = CompareVersions(package.Version, result.CurrentVersion);
            result.NewVersion = string.IsNullOrWhiteSpace(package.Version) ? "未知版本" : package.Version;
            result.IsUpgrade = cmp > 0;
            result.IsDowngrade = cmp < 0;
            result.SameVersion = cmp == 0;
            if (result.IsDowngrade)
                result.Notes.Add("注意：包内版本比当前版本旧，属于「降级」安装。");
            if (result.SameVersion)
                result.Notes.Add("包内版本与当前版本相同，将重新覆盖文件（用于修复损坏）。");

            // --- 备份将被覆盖 / 删除的文件 ---
            // 备份的是「当前已安装（即将被覆盖）的文件」，所以目录名必须用当前旧版本号，
            // 而不是新包版本号。否则目录名与实际内容不符（如 v0.114.0 目录里其实是 v0.113.0 的文件），
            // 回滚时会误以为恢复到了新版本，实际版本号没变。
            string backupVer = !string.IsNullOrWhiteSpace(result.CurrentVersion)
                               && result.CurrentVersion != "未知版本"
                ? result.CurrentVersion
                : "unknown_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var backup = BackupDirFor(backupVer);
            if (Directory.Exists(backup)) Directory.Delete(backup, true);
            Directory.CreateDirectory(backup);

            var sourceFiles = Directory.GetFiles(packageRoot, "*", SearchOption.AllDirectories);
            var relSource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in sourceFiles)
                relSource[Path.GetRelativePath(packageRoot, f)] = f;

            int replaced = 0, removed = 0;
            var removedList = new List<string>();

            // 1) 备份并覆盖包内文件（这一步最耗时，逐文件回报进度）
            int total = relSource.Count, idx = 0;
            progress?.Report(new GameInstallProgress
            { Stage = "正在备份并写入文件…", Percent = 0, Detail = $"0 / {total}" });
            foreach (var (rel, src) in relSource)
            {
                var dest = Path.Combine(Paths.Root, rel);
                if (ShouldKeepExisting(rel, File.Exists(dest)))
                {
                    if (IsEmuFile(rel))
                        result.Notes.Add($"已保留现有 Steam 模拟器文件，未用包内的覆盖：{rel}");
                    idx++;
                    continue;
                }
                bool existedBefore = File.Exists(dest);
                if (File.Exists(dest))
                {
                    var bak = Path.Combine(backup, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(bak)!);
                    try { File.Copy(dest, bak, true); }
                    catch (Exception ex) { Log.Write($"备份失败 {rel}: {ex.Message}"); }
                }
                else existedBefore = false;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(src, dest, true);
                replaced++;
                if (!existedBefore) result.AddedFiles.Add(rel);

                idx++;
                if (idx % 20 == 0 || idx == total)
                    progress?.Report(new GameInstallProgress
                    {
                        Stage = "正在备份并写入文件…",
                        Percent = total > 0 ? idx * 100.0 / total : -1,
                        Detail = $"{idx} / {total}"
                    });
            }

            // 2) 不删除包外的游戏文件。
            //    绿色版常带有本体包里没有的额外文件（Steam 模拟器 steam_api64.dll、
            //    破解补丁、语言包等），删掉会导致游戏无法启动。
            //    只把包外文件列进备注，让用户自己决定。
            foreach (var old in EnumerateGameFiles(Paths.Root))
            {
                var rel = Path.GetRelativePath(Paths.Root, old);
                if (relSource.ContainsKey(rel) || IsPreserved(rel)) continue;
                removedList.Add(rel);
            }
            if (removedList.Count > 0)
                result.Notes.Add($"保留了 {removedList.Count} 个本体包之外的原有文件（绿色版附加文件不会被删除）。");

            // 3) 清理空目录（不含用户资产目录）
            foreach (var dir in EnumerateEmptyGameDirs(Paths.Root))
            {
                try { Directory.Delete(dir); } catch { }
            }

            result.ReplacedFiles = replaced;
            result.RemovedFiles = removed;
            result.BackupDir = backup;
            progress?.Report(new GameInstallProgress { Stage = "正在收尾…", Percent = 100 });

            // 记录本次新增的文件，供回滚时精确删除
            try
            {
                var manifest = Path.Combine(backup, "_added_files.txt");
                File.WriteAllLines(manifest, result.AddedFiles, new UTF8Encoding(false));
            }
            catch { /* 清单缺失只影响回滚精度，不影响安装 */ }

            result.Ok = true;
            result.Message = $"安装完成：{result.CurrentVersion} → {result.NewVersion}，" +
                            $"覆盖 {replaced} 个文件" +
                            (removedList.Count > 0 ? $"，保留 {removedList.Count} 个原有附加文件" : "") +
                            $"。旧文件已备份到 {backup}";
            Log.Write(result.Message);
            return result;
        }
        catch (Exception ex)
        {
            Log.Write("导入本体失败: " + ex);
            return Fail(result, "导入失败：" + ex.Message);
        }
    }

    private static GameInstallResult Fail(GameInstallResult r, string msg)
    {
        r.Ok = false; r.Message = msg; Log.Write(msg); return r;
    }

    /// <summary>
    /// 包里的这个文件要不要跳过（保留本地已有内容）。
    /// 用户资产 / 启动器文件：永远不写；
    /// Steam 模拟器文件：本地已经有才保留（不同包的模拟器互相覆盖会起不来），
    /// 本地根本没有时必须写进来 —— 否则全新安装的游戏会报
    /// "Unable to load DLL 'steam_api64'（0x8007007E）" 直接进不去。
    /// </summary>
    internal static bool ShouldKeepExisting(string relativePath, bool destExists)
    {
        if (!IsPreserved(relativePath)) return false;
        return !IsEmuFile(relativePath) || destExists;
    }

    /// <summary>相对路径是否属于必须保留的用户资产 / 启动器文件。</summary>
    public static bool IsPreserved(string relativePath)
    {
        var top = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        foreach (var keep in PreserveNames)
            if (string.Equals(top, keep, StringComparison.OrdinalIgnoreCase)) return true;

        return IsEmuFile(relativePath);
    }

    /// <summary>
    /// 是否属于 Steam 模拟器文件（steam_api64.dll 等）。
    /// 目录按前缀匹配，文件按「任意层级的文件名」匹配——steam_api64.dll 实际位于
    /// data_sts2_windows_x86_64/ 之下，不在根目录。
    /// </summary>
    public static bool IsEmuFile(string relativePath)
    {
        var norm = relativePath.Replace('\\', '/');
        var fileName = Path.GetFileName(norm.TrimEnd('/'));
        foreach (var keep in PreserveEmuFiles)
        {
            bool isDir = keep == "steam_settings";
            if (isDir)
            {
                if (norm.Equals(keep, StringComparison.OrdinalIgnoreCase)
                    || norm.StartsWith(keep + "/", StringComparison.OrdinalIgnoreCase)) return true;
            }
            else if (fileName.Equals(keep, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }    /// <summary>枚举游戏根目录下所有文件（不含用户资产目录）。</summary>
    private static IEnumerable<string> EnumerateGameFiles(string root)
    {
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, f);
            if (IsPreserved(rel)) continue;
            yield return f;
        }
    }

    private static IEnumerable<string> EnumerateEmptyGameDirs(string root)
    {
        var dirs = Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                          .OrderByDescending(d => d.Length);
        foreach (var d in dirs)
        {
            var rel = Path.GetRelativePath(root, d);
            if (IsPreserved(rel)) continue;
            if (!Directory.EnumerateFileSystemEntries(d).Any()) yield return d;
        }
    }

    /// <summary>
    /// 从备份回滚到安装前的状态。
    /// 备份里的文件覆盖回游戏目录；同时删除「本次安装新增、但备份里没有」的文件，
    /// 让游戏目录真正回到安装前的样子。
    /// </summary>
    public static (bool Ok, string Message) Rollback(string backupDir)
        => Rollback(backupDir, null);

    /// <summary>
    /// 回滚前快照当前版本：把「目标备份涉及的文件」在当前版本里的内容存到以当前版本命名的备份目录，
    /// 这样切换过去之后还能再切回来（双向）。已有该版本的备份时直接复用，不重复复制大文件。
    /// 返回快照目录；无法快照（版本未知/失败）返回 null。
    /// </summary>
    private static string? SnapshotCurrentVersion(string targetBackupDir, IProgress<GameInstallProgress>? progress)
    {
        string cur = Models.GameInfo.Version;
        if (string.IsNullOrWhiteSpace(cur) || cur == "未知版本") return null;

        var snapDir = BackupDirFor(cur);
        string snapFull = Path.GetFullPath(snapDir).TrimEnd(Path.DirectorySeparatorChar);
        string tgtFull = Path.GetFullPath(targetBackupDir).TrimEnd(Path.DirectorySeparatorChar);
        if (string.Equals(snapFull, tgtFull, StringComparison.OrdinalIgnoreCase)) return snapDir; // 目标就是当前版本
        if (Directory.Exists(snapDir)) return snapDir; // 已有当前版本备份，直接复用

        // 目标备份涉及、且当前游戏目录里存在的文件（= 切换时会被覆盖的那批）
        var rels = new List<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(targetBackupDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(targetBackupDir, f);
                if (rel.Equals("_added_files.txt", StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(Path.Combine(Paths.Root, rel))) rels.Add(rel);
            }
        }
        catch (Exception ex) { Log.Write("回滚前快照-列举文件失败: " + ex); return null; }
        if (rels.Count == 0) return null;

        try
        {
            Directory.CreateDirectory(snapDir);
            int total = rels.Count, idx = 0;
            progress?.Report(new GameInstallProgress
            { Stage = $"正在备份当前版本 {cur}（以便随时切回）…", Percent = 0, Detail = $"0 / {total}" });
            foreach (var rel in rels)
            {
                var src = Path.Combine(Paths.Root, rel);
                var dst = Path.Combine(snapDir, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Copy(src, dst, true);
                idx++;
                if (idx % 20 == 0 || idx == total)
                    progress?.Report(new GameInstallProgress
                    {
                        Stage = $"正在备份当前版本 {cur}（以便随时切回）…",
                        Percent = total > 0 ? idx * 100.0 / total : -1,
                        Detail = $"{idx} / {total}"
                    });
            }
            return snapDir;
        }
        catch (Exception ex)
        {
            Log.Write("回滚前快照当前版本失败: " + ex);
            try { if (Directory.Exists(snapDir)) Directory.Delete(snapDir, true); } catch { }
            return null;
        }
    }

    /// <summary>带进度的回滚（供 UI 后台线程调用）。回滚前自动快照当前版本，支持双向切换。</summary>
    public static (bool Ok, string Message) Rollback(string backupDir, IProgress<GameInstallProgress>? progress)
    {
        try
        {
            if (!Directory.Exists(backupDir))
                return (false, "找不到备份目录：" + backupDir);

            // 先快照当前版本，保证切过去之后还能再切回来
            var snap = SnapshotCurrentVersion(backupDir, progress);

            var backupFiles = new HashSet<string>(
                Directory.EnumerateFiles(backupDir, "*", SearchOption.AllDirectories)
                          .Select(f => Path.GetRelativePath(backupDir, f)),
                StringComparer.OrdinalIgnoreCase);

            var all = Directory.EnumerateFiles(backupDir, "*", SearchOption.AllDirectories).ToList();
            int total = all.Count, idx = 0;
            progress?.Report(new GameInstallProgress
            { Stage = "正在从备份恢复文件…", Percent = 0, Detail = $"0 / {total}" });

            int restored = 0;
            foreach (var f in all)
            {
                var rel = Path.GetRelativePath(backupDir, f);
                var dest = Path.Combine(Paths.Root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(f, dest, true);
                restored++;

                idx++;
                if (idx % 20 == 0 || idx == total)
                    progress?.Report(new GameInstallProgress
                    {
                        Stage = "正在从备份恢复文件…",
                        Percent = total > 0 ? idx * 100.0 / total : -1,
                        Detail = $"{idx} / {total}"
                    });
            }

            // 删除安装时新增的文件（按安装时记录的清单精确删除，不误伤用户后来添加的东西）
            progress?.Report(new GameInstallProgress { Stage = "正在清理新增文件…", Percent = -1 });
            int removed = 0;
            var addedManifest = Path.Combine(backupDir, "_added_files.txt");
            if (File.Exists(addedManifest))
            {
                foreach (var rel in File.ReadAllLines(addedManifest))
                {
                    if (string.IsNullOrWhiteSpace(rel)) continue;
                    var target = Path.Combine(Paths.Root, rel);
                    if (!File.Exists(target)) continue;
                    try { File.Delete(target); removed++; }
                    catch (Exception ex) { Log.Write($"回滚删除失败 {rel}: {ex.Message}"); }
                }
            }

            foreach (var dir in EnumerateEmptyGameDirs(Paths.Root))
            {
                try { Directory.Delete(dir); } catch { }
            }

            progress?.Report(new GameInstallProgress { Stage = "正在收尾…", Percent = 100 });
            string snapInfo = snap != null
                ? $"\n已把切换前的版本备份为「{Path.GetFileName(snap)}」，随时可以再切回去。"
                : "\n（未能备份切换前的版本，如需切回请重新导入对应本体包。）";
            return (true, $"已从备份恢复 {restored} 个文件" +
                          (removed > 0 ? $"，移除 {removed} 个新增文件" : "") + "。" + snapInfo);
        }
        catch (Exception ex)
        {
            Log.Write("回滚失败: " + ex);
            return (false, "回滚失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 删除当前游戏本体：移除本体文件（主程序 / 资源包 / 版本信息 / 引擎数据目录 / 本体附加文件）
    /// 和联机补丁文件；保留 mods、mods_disabled、启动器自身、配置、日志、说明文档与历史备份。
    /// 删除后可重新导入本体包，或从历史备份「切换到选中版本」恢复。
    /// </summary>
    public static (bool Ok, string Message) UninstallGame(string? root = null)
    {
        root ??= Paths.Root;
        if (!File.Exists(Path.Combine(root, "SlayTheSpire2.exe")))
            return (false, "当前没有安装游戏本体，无需删除。");

        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            // 1) 本体包文件与本体附加文件（排除 mods / 启动器资产）
            foreach (var f in EnumerateGameFiles(root)) targets.Add(f);
            // 2) Steam 模拟器文件（data_sts2_windows_x86_64\steam_api64.dll 等）也属于本体
            //    （只扫描非保留目录，避免误删 mods 里同名的 dll）
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, f);
                var top = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                if (PreserveNames.Any(k => string.Equals(top, k, StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (IsEmuFile(rel)) targets.Add(f);
            }
            // 3) 联机补丁代理文件（winmm.dll / SteamFix64.dll / Sts2NetFix.dll 等）
            foreach (var rel in OnlinePatchService.PatchOwnedFiles)
            {
                var p = Path.Combine(root, rel);
                if (File.Exists(p)) targets.Add(p);
            }
        }
        catch (Exception ex)
        {
            Log.Write("列举本体文件失败: " + ex);
            return (false, "列举本体文件失败：" + ex.Message);
        }

        int deleted = 0;
        var failed = new List<string>();
        foreach (var f in targets)
        {
            try
            {
                File.Delete(f);
                deleted++;
            }
            catch (Exception ex)
            {
                var rel = Path.GetRelativePath(root, f);
                failed.Add(rel);
                Log.Write($"删除本体文件失败 {rel}: {ex.Message}");
            }
        }

        // 清理删空的目录（data_sts2_windows_x86_64、controller_config 等），不碰保留目录
        try
        {
            foreach (var d in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                var rel = Path.GetRelativePath(root, d);
                if (IsPreserved(rel)) continue;
                try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch { }
            }
        }
        catch (Exception ex) { Log.Write("清理空目录失败: " + ex.Message); }

        if (failed.Count > 0)
        {
            var msg = $"已删除 {deleted} 个本体文件，但有 {failed.Count} 个文件未能删除（可能被占用）：" +
                      string.Join("、", failed.Take(5)) + (failed.Count > 5 ? " …" : "") +
                      "。请退出游戏 / 关闭占用程序后再试一次。";
            Log.Write("删除游戏本体: " + msg);
            return (false, msg);
        }

        var done = $"已删除游戏本体：移除 {deleted} 个文件（含联机补丁文件），保留了 mods、启动器配置与历史备份。可随时重新导入本体包恢复。";
        Log.Write("删除游戏本体: " + done);
        return (true, done);
    }

    /// <summary>
    /// 删除一个历史备份目录（不可恢复）。只允许删除备份根目录之下的子目录，
    /// 传了别的路径（如游戏目录、备份根目录本身）一律拒绝。
    /// </summary>
    public static (bool Ok, string Message) DeleteBackup(string backupDir, string? backupRoot = null)
    {
        backupRoot ??= BackupRoot;
        try
        {
            if (string.IsNullOrWhiteSpace(backupDir) || !Directory.Exists(backupDir))
                return (false, "找不到备份目录：" + backupDir);

            var rootFull = Path.GetFullPath(backupRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                           + Path.DirectorySeparatorChar;
            var dirFull = Path.GetFullPath(backupDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
            if (string.Equals(dirFull, rootFull, StringComparison.OrdinalIgnoreCase)
                || !dirFull.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                return (false, "只能删除历史备份目录，已拒绝：" + backupDir);

            // 备份里的文件可能带只读属性，先清掉再删
            foreach (var f in Directory.EnumerateFiles(backupDir, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var attr = File.GetAttributes(f);
                    if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(f, attr & ~FileAttributes.ReadOnly);
                }
                catch { }
            }
            Directory.Delete(backupDir, true);

            var msg = $"已删除历史备份「{Path.GetFileName(backupDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))}」。";
            Log.Write("删除历史备份: " + backupDir);
            return (true, msg);
        }
        catch (Exception ex)
        {
            Log.Write("删除历史备份失败: " + ex);
            return (false, "删除历史备份失败（文件可能被占用）：" + ex.Message);
        }
    }

    /// <summary>列出可用的历史备份。</summary>
    public static List<string> ListBackups()
    {
        try
        {
            if (!Directory.Exists(BackupRoot)) return new List<string>();
            return Directory.EnumerateDirectories(BackupRoot).OrderByDescending(d => d).ToList();
        }
        catch { return new List<string>(); }
    }
}
