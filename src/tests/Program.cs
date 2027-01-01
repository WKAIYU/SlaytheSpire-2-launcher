using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Sts2Launcher;
using Sts2Launcher.Models;
using Sts2Launcher.Services;

int pass = 0, fail = 0;

void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + name + (detail.Length > 0 ? "   | " + detail : ""));
    if (ok) pass++; else fail++;
}

var root = Paths.Root;
var samples = Path.Combine(root, "samples");
var vendor = Path.GetFullPath(Path.Combine(root, "..", "..", "..", "..", "vendor"));

foreach (var dir in new[] { Paths.ModsDir, Paths.DisabledDir, Paths.TempModsDir, samples, Paths.ToolsDir })
    if (Directory.Exists(dir)) Directory.Delete(dir, true);
foreach (var file in new[] { Paths.StatePath, Paths.ConfigPath, Paths.LogPath, Paths.PendingModsPath })
    if (File.Exists(file)) File.Delete(file);

Directory.CreateDirectory(Paths.ToolsDir);
File.Copy(Path.Combine(vendor, "7z.exe"), Paths.SevenZipExe, true);
File.Copy(Path.Combine(vendor, "7z.dll"), Path.Combine(Paths.ToolsDir, "7z.dll"), true);

Directory.CreateDirectory(samples);

// 样本 1：带清单的文件夹
var folderMod = Path.Combine(samples, "DemoFolder");
Directory.CreateDirectory(folderMod);
File.WriteAllText(Path.Combine(folderMod, "demo.json"),
    "{\"id\":\"demo\",\"name\":\"示例 Mod\",\"version\":\"1.2.3\"}", Encoding.UTF8);
File.WriteAllBytes(Path.Combine(folderMod, "demo.pck"), new byte[] { 1, 2, 3 });

// 样本 2：zip（根下清单 + 一层子目录）
var zipSrc = Path.Combine(samples, "_zipsrc");
Directory.CreateDirectory(Path.Combine(zipSrc, "assets"));
File.WriteAllText(Path.Combine(zipSrc, "zipmod.json"), "{\"name\":\"Zip Mod\"}", Encoding.UTF8);
File.WriteAllText(Path.Combine(zipSrc, "assets", "a.txt"), "hello", Encoding.UTF8);
var zipPath = Path.Combine(samples, "pack.zip");
ZipFile.CreateFromDirectory(zipSrc, zipPath);

// 样本 3：7z（用随附组件创建）
var sevenZipPath = Path.Combine(samples, "pack.7z");
var mk = new ProcessStartInfo
{
    FileName = Paths.SevenZipExe,
    UseShellExecute = false,
    CreateNoWindow = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true
};
mk.ArgumentList.Add("a");
mk.ArgumentList.Add("-t7z");
mk.ArgumentList.Add("-y");
mk.ArgumentList.Add("-bso0");
mk.ArgumentList.Add(sevenZipPath);
mk.ArgumentList.Add(Path.Combine(zipSrc, "*"));
using (var p = Process.Start(mk))
{
    p!.StandardOutput.ReadToEnd();
    p.WaitForExit();
    if (p.ExitCode != 0) throw new Exception("创建 7z 样本失败");
}
Check("7-Zip 组件可运行（创建 7z 样本）", File.Exists(sevenZipPath));

// 样本 4：单文件，缺少清单
var singlePck = Path.Combine(samples, "single.pck");
File.WriteAllBytes(singlePck, new byte[] { 9, 9, 9 });

// 样本 5：恶意 zip（路径穿越）
var badZip = Path.Combine(samples, "bad.zip");
using (var archive = ZipFile.Open(badZip, ZipArchiveMode.Create))
{
    using (var w = new StreamWriter(archive.CreateEntry("../evil.txt").Open()))
        w.Write("evil");
    using (var w = new StreamWriter(archive.CreateEntry("ok.json").Open()))
        w.Write("{\"name\":\"ok\"}");
}

Console.WriteLine("\n[导入矩阵]");
var results = ImportService.Import(new[] { folderMod, zipPath, sevenZipPath, singlePck, badZip });
foreach (var r in results)
    Console.WriteLine($"         {r.Name}: {(r.Ok ? "OK" : "拒绝/失败")} - {r.Message}");

Check("文件夹导入", results.Any(r => r.Name == "DemoFolder" && r.Ok && !r.MissingManifest));
Check("zip 导入（含子目录）", results.Any(r => r.Name == "pack" && r.Ok && !r.MissingManifest));
Check("7z 导入", results.Any(r => r.Name.StartsWith("pack") && r.Ok));
var single = results.FirstOrDefault(r => r.Name.StartsWith("single"));
Check("单文件缺清单：仍导入 + 明确提示", single.Ok && single.MissingManifest
      && single.Message.Contains("游戏不会识别"));
Check("恶意包被拒绝", results.Any(r => r.Name == "bad.zip" && !r.Ok));
Check("恶意包未写出 mods 目录",
      !Directory.EnumerateFiles(Paths.ModsDir, "evil.txt", SearchOption.AllDirectories).Any());

// 重复检验：相同版本静默替换（目录名不变、不产生 _2）
var again = ImportService.Import(new[] { folderMod });
Check("相同版本：静默替换，不产生 _2", again.Any(r => r.Ok && r.Name == "DemoFolder")
      && !again.Any(r => r.Name == "DemoFolder_2"));

Console.WriteLine("\n[扫描与启停]");
var mods = ModScanner.Scan();
var demo = mods.FirstOrDefault(m => m.DirName == "DemoFolder");
Check("扫描到全部 Mod", mods.Count >= 3, $"共 {mods.Count} 个");
Check("解析清单名称与版本", demo != null && demo.DisplayName == "示例 Mod" && demo.Version == "1.2.3");
Check("缺清单状态标记", mods.Any(m => m.DirName.StartsWith("single") && !m.HasManifest && m.Status == "缺少清单"));

// 自定义名字：写进配置 → 重新扫描后列表显示改过的名字；清掉就回到自动识别的名字
{
    var cfg = ConfigService.Load();
    cfg.ModAliases ??= new Dictionary<string, string>();
    cfg.ModAliases["DemoFolder"] = "我的示例";
    ConfigService.Save(cfg);
    var renamed = ModScanner.Scan().FirstOrDefault(m => m.DirName == "DemoFolder");
    Check("改名-扫描后显示自定义名", renamed != null && renamed.NameText == "我的示例"
          && renamed.HasCustomName && renamed.NameToolTip == "原名：示例 Mod");

    cfg.ModAliases.Remove("DemoFolder");
    ConfigService.Save(cfg);
    var aliasCleared = ModScanner.Scan().FirstOrDefault(m => m.DirName == "DemoFolder");
    Check("改名-清掉别名回到自动名", aliasCleared != null && aliasCleared.NameText == "示例"
          && !aliasCleared.HasCustomName && aliasCleared.NameToolTip == "示例 Mod");
}

if (demo != null)
{
    var (ok1, _) = ModToggle.SetEnabled(demo, false);
    Check("取消勾选移到 mods_disabled", ok1
          && Directory.Exists(Path.Combine(Paths.DisabledDir, demo.DirName))
          && !Directory.Exists(demo.SourceDir));
    var reloaded = ModScanner.Scan().First(m => m.DirName == demo.DirName);
    var (ok2, _) = ModToggle.SetEnabled(reloaded, true);
    Check("重新勾选移回 mods", ok2 && Directory.Exists(Path.Combine(Paths.ModsDir, demo.DirName)));
}

Console.WriteLine("\n[重复检验：升级 / 降级]");
// 更高版本：经确认回调（返回 true）后替换
var higher = Path.Combine(samples, "Higher");
Directory.CreateDirectory(higher);
File.WriteAllText(Path.Combine(higher, "demo.json"),
    "{\"id\":\"demo\",\"name\":\"示例 Mod\",\"version\":\"1.3.0\"}", Encoding.UTF8);
var upgraded = ImportService.Import(new[] { higher }, _ => true);
Check("更高版本：确认后替换成功", upgraded.Any(r => r.Ok && r.Name == "DemoFolder"));
var afterUp = ModScanner.Scan().First(m => m.DirName == "DemoFolder");
Check("更高版本：版本号已更新为 1.3.0", afterUp.Version == "1.3.0");

// 更低版本：跳过，保留已安装的新版本
var lower = Path.Combine(samples, "Lower");
Directory.CreateDirectory(lower);
File.WriteAllText(Path.Combine(lower, "demo.json"),
    "{\"id\":\"demo\",\"version\":\"1.0.0\"}", Encoding.UTF8);
var downgraded = ImportService.Import(new[] { lower });
Check("更低版本：跳过且不替换", downgraded.Any(r => r.Skipped)
      && ModScanner.Scan().First(m => m.DirName == "DemoFolder").Version == "1.3.0");

// 更高版本：取消（回调返回 false）则不替换
var higher2 = Path.Combine(samples, "Higher2");
Directory.CreateDirectory(higher2);
File.WriteAllText(Path.Combine(higher2, "demo.json"),
    "{\"id\":\"demo\",\"version\":\"9.9.9\"}", Encoding.UTF8);
var declined = ImportService.Import(new[] { higher2 }, _ => false);
Check("更高版本：取消后保留旧版", declined.Any(r => r.Skipped)
      && ModScanner.Scan().First(m => m.DirName == "DemoFolder").Version == "1.3.0");

Console.WriteLine("\n[原版运行兜底]");
VanillaGuard.Prepare();
Check("启动前临时移开 mods", !Directory.Exists(Paths.ModsDir)
      && Directory.Exists(Paths.TempModsDir) && File.Exists(Paths.StatePath));
Paths.EnsureDirs();
Check("兜底期间不会误建空 mods", !Directory.Exists(Paths.ModsDir));
VanillaGuard.Restore();
Check("游戏退出后自动复原", Directory.Exists(Paths.ModsDir)
      && !Directory.Exists(Paths.TempModsDir) && !File.Exists(Paths.StatePath));

VanillaGuard.Prepare();
var heal = VanillaGuard.SelfHeal();
Check("强杀后启动自愈", Directory.Exists(Paths.ModsDir) && !Directory.Exists(Paths.TempModsDir), heal);

Console.WriteLine("\n[路径安全]");
Check("拒绝 .. / 绝对路径 / 盘符",
      !PathSafety.IsSafeRelative(root, "..\\evil.txt")
      && !PathSafety.IsSafeRelative(root, "../evil.txt")
      && !PathSafety.IsSafeRelative(root, "C:\\evil.txt")
      && !PathSafety.IsSafeRelative(root, "a|b.txt"));
Check("接受正常相对路径", PathSafety.IsSafeRelative(root, "assets/a.txt"));

Console.WriteLine("\n[1.2.0 · 清单字段 / 依赖图]");
foreach (var dir in new[] { Paths.ModsDir, Paths.DisabledDir })
    if (Directory.Exists(dir)) Directory.Delete(dir, true);
Directory.CreateDirectory(Paths.ModsDir);
Directory.CreateDirectory(Paths.DisabledDir);

void MakeMod(string dirName, string json)
{
    var d = Path.Combine(Paths.ModsDir, dirName);
    Directory.CreateDirectory(d);
    File.WriteAllText(Path.Combine(d, dirName + ".json"), json, Encoding.UTF8);
}

MakeMod("BaseLib", "{\"id\":\"baselib\",\"name\":\"基础库\",\"version\":\"1.0.0\"}");
MakeMod("FlagMod", "{\"id\":\"flagmod\",\"name\":\"标记 Mod\",\"version\":\"2.0.0\",\"affects_gameplay\":false}");
MakeMod("NeedsBase", "{\"id\":\"needsbase\",\"name\":\"需要基础库\",\"version\":\"1.0.0\",\"dependencies\":[{\"id\":\"baselib\",\"min_version\":\"2.0.0\"}]}");
MakeMod("CycleA", "{\"id\":\"cyclea\",\"name\":\"环 A\",\"version\":\"1.0.0\",\"dependencies\":[\"cycleb\"]}");
MakeMod("CycleB", "{\"id\":\"cycleb\",\"name\":\"环 B\",\"version\":\"1.0.0\",\"dependencies\":[\"cyclea\"]}");
MakeMod("MissingDep", "{\"id\":\"missingdep\",\"name\":\"缺前置\",\"version\":\"1.0.0\",\"dependencies\":[\"nobody\"]}");

var scanned = ModScanner.Scan();
var flag = scanned.First(m => m.DirName == "FlagMod");
Check("affects_gameplay=false 已解析并生成展示文案",
      flag.AffectsGameplay == false && flag.AffectsGameplayText == "不影响对局"
      && flag.VersionLine.Contains("不影响对局"));
Check("未声明 affects_gameplay 时为 null",
      scanned.First(m => m.DirName == "BaseLib").AffectsGameplay == null);

var needs = scanned.First(m => m.DirName == "NeedsBase");
Check("dependencies 的 min_version 被结构化保留",
      needs.DependencySpecs.Count == 1 && needs.DependencySpecs[0].MinVersion == "2.0.0");
Check("前置版本过低被检出并写入 ProblemLine",
      needs.VersionMismatchDeps.Count == 1 && needs.HasProblem
      && needs.ProblemLine.Contains("前置版本过低"));
Check("缺失前置仍被检出",
      scanned.First(m => m.DirName == "MissingDep").MissingDeps.Contains("nobody"));
var ca = scanned.First(m => m.DirName == "CycleA");
var cb = scanned.First(m => m.DirName == "CycleB");
Check("循环依赖检出（环上双方都标记）",
      ca.CyclicDeps.Count > 0 && cb.CyclicDeps.Count > 0
      && ca.ProblemLine.Contains("循环依赖"));

Console.WriteLine("\n[1.2.0 · 顺序配置与纯本地预览]");
var orderCfg = ConfigService.Load();
var savedOrder = new List<string> { "NeedsBase", "FlagMod", "BaseLib" };
orderCfg.ModOrder = savedOrder;
ConfigService.Save(orderCfg);
var ordered = ModScanner.Scan();
// 1.2.1 起 ModOrder 是「同级排序」：依赖包会被拓扑排序自动提到前面，
// 其余没有依赖关系的 Mod 之间仍然沿用配置里的先后。
Check("同级顺序仍沿用配置里的 ModOrder",
      ordered.FindIndex(m => m.DirName == "NeedsBase") < ordered.FindIndex(m => m.DirName == "FlagMod")
      && ordered.FindIndex(m => m.DirName == "FlagMod") < ordered.FindIndex(m => m.DirName == "MissingDep"));
Check("依赖包自动前置到依赖它的 Mod 之前",
      ordered.FindIndex(m => m.DirName == "BaseLib") < ordered.FindIndex(m => m.DirName == "NeedsBase"));
var preview = new List<ModItem>(ordered);
var first = preview[0].DirName;
var second = preview[1].DirName;
Check("Move 上下移只改内存列表",
      ModScanner.Move(preview, 0, 1) && preview[0].DirName == second
      && preview[1].DirName == first);
Check("Move 越界返回 false", !ModScanner.Move(preview, -1, 0) && !ModScanner.Move(preview, 0, 99));
Check("纯本地预览不改写配置", ConfigService.Load().ModOrder.SequenceEqual(savedOrder));

Console.WriteLine("\n[1.2.1 · 游戏加载顺序与依赖包]");

ModItem M(string dir, string id, params string[] deps) => new()
{
    DirName = dir, DisplayName = dir, ModId = id, IsEnabled = true,
    Dependencies = deps.ToList()
};

// 故意打乱：App → UI → Core，Extra 也依赖 Core，Solo 无依赖
var core = M("Core", "core");
var ui = M("UI", "ui", "core");
var app = M("App", "app", "ui");
var extra = M("Extra", "extra", "core");
var solo = M("Solo", "solo");
var chain = new List<ModItem> { app, solo, ui, extra, core };
var loadOrdered = ModLoadOrder.Apply(chain);
int IndexOf(List<ModItem> list, string dir) => list.FindIndex(x => x.DirName == dir);
Check("多级链式依赖全部前置",
      IndexOf(loadOrdered, "Core") < IndexOf(loadOrdered, "UI")
      && IndexOf(loadOrdered, "UI") < IndexOf(loadOrdered, "App")
      && IndexOf(loadOrdered, "Core") < IndexOf(loadOrdered, "Extra"));
Check("拓扑排序稳定且不丢 Mod",
      loadOrdered.Count == chain.Count
      && loadOrdered.Select(x => x.DirName).Distinct().Count() == chain.Count);
Check("加载序号从 1 连续编号",
      loadOrdered.Select(x => x.LoadIndex).SequenceEqual(Enumerable.Range(1, chain.Count)));
Check("依赖包被标注且记录被谁依赖",
      core.IsDependency && core.DependedOnBy.Count == 2
      && core.DependedOnBy.Contains("UI") && core.DependedOnBy.Contains("Extra")
      && !app.IsDependency && !solo.IsDependency);
Check("徽章文案含加载序号与前置说明",
      core.LoadIndexText.StartsWith("#") && core.HasBadges
      && core.LoadOrderHint.Contains("声明为前置"));

var off = M("Off", "off", "core");
off.IsEnabled = false;
var mixed = ModLoadOrder.Apply(new List<ModItem> { app, off, solo, ui, core });
Check("禁用 Mod 排在最后且不占加载序号",
      mixed[^1].DirName == "Off" && off.LoadIndex == 0 && !off.IsInLoadOrder
      && mixed.Where(x => x.IsEnabled).All(x => x.LoadIndex > 0));

var cycA = M("CycA", "cyca", "cycb");
var cycB = M("CycB", "cycb", "cyca");
var cycSolo = M("CycSolo", "cycsolo");
var cyc = ModLoadOrder.Apply(new List<ModItem> { cycA, cycB, cycSolo });
Check("循环依赖不丢 Mod、不死锁",
      cyc.Count == 3 && cyc.Select(x => x.DirName).Distinct().Count() == 3
      && cycA.IsDependency && cycB.IsDependency);

var selfDep = M("SelfDep", "selfdep", "selfdep", "selfdep");
var selfOrdered = ModLoadOrder.Apply(new List<ModItem> { selfDep, M("Other", "other") });
Check("自依赖与重复声明不产生错误约束",
      selfOrdered.Count == 2 && selfDep.IsInLoadOrder && !selfDep.IsDependency);

var noId = M("LibDir", "");
var needsDir = M("NeedsDir", "needsdir", "LibDir");
var byDir = ModLoadOrder.Apply(new List<ModItem> { needsDir, noId });
Check("未声明 id 的 Mod 用目录名匹配依赖",
      byDir[0].DirName == "LibDir" && noId.IsDependency);

var offLib = M("OffLib", "offlib");
offLib.IsEnabled = false;
var needsOffLib = M("NeedsOffLib", "needsofflib", "offlib");
var offDepOrdered = ModLoadOrder.Apply(new List<ModItem> { needsOffLib, offLib });
Check("前置被禁用时不形成约束、不丢 Mod",
      offDepOrdered.Count == 2 && needsOffLib.IsInLoadOrder
      && !offLib.IsInLoadOrder && offLib.IsDependency);

var ghost = M("GhostDependent", "ghostdependent", "ghostlib");
var ghostOrdered = ModLoadOrder.Apply(new List<ModItem> { ghost, M("Plain", "plain") });
Check("缺失前置不形成约束",
      ghostOrdered.Count == 2 && ghost.IsInLoadOrder && !ghost.IsDependency);

Check("Scan 直接返回已校正的加载顺序",
      ordered.First(m => m.DirName == "BaseLib").IsDependency
      && ordered.First(m => m.DirName == "BaseLib").IsInLoadOrder
      && ordered.Select(m => m.LoadIndex).Where(i => i > 0).OrderBy(i => i)
                .SequenceEqual(Enumerable.Range(1, ordered.Count(m => m.IsEnabled))));

Console.WriteLine("\n[1.2.0 · 日志与已装清单对齐]");
var report = new ModLoadReport();
report.Loaded.Add("BaseLib");
report.Loaded.Add("FlagMod.dll");
report.Skipped.Add("cyclea");
report.Failed.Add(("NeedsBase", "初始化异常"));
Check("日志名归一化（路径 + 扩展名）",
      ModLoadAlignment.Normalize("C:/mods/FlagMod.dll") == "flagmod");
var aligned = ModLoadAlignment.Align(report, ordered);
Check("按 ModId 对齐成功 / 失败 / 跳过",
      aligned.Rows.Any(r => r.DirName == "BaseLib" && r.State == "成功")
      && aligned.Rows.Any(r => r.DirName == "FlagMod" && r.State == "成功")
      && aligned.Rows.Any(r => r.DirName == "CycleA" && r.State == "跳过")
      && aligned.Rows.Any(r => r.DirName == "NeedsBase" && r.State == "失败"));
Check("装了但没加载上被标出", aligned.NotLoaded.Count == 2
      && aligned.Rows.Count(r => r.State == "未加载") == 2);

Console.WriteLine("\n[1.8.2 · 目录内多模块清单（BaseLib 自带 Helper）]");
// 真实案例：BaseLib.v3.4.8 目录里同时有 BaseLib.json 与 BaseLibCompatibilityHelper.json，
// 而 BaseLib.json 自己又依赖 BaseLibCompatibilityHelper —— 之前按「一个目录一个 id」建索引，
// 于是 BaseLib 被误报「缺少前置 BaseLibCompatibilityHelper」。
void MakeModFiles(string dirName, params (string File, string Json)[] files)
{
    var d = Path.Combine(Paths.ModsDir, dirName);
    Directory.CreateDirectory(d);
    foreach (var f in files)
        File.WriteAllText(Path.Combine(d, f.File), f.Json, Encoding.UTF8);
}

MakeModFiles("MultiLib.v3.4.8",
    ("MultiLib.json",
     "{\"id\":\"MultiLib\",\"name\":\"多模块库\",\"version\":\"v3.4.8\",\"affects_gameplay\":false," +
     "\"dependencies\":[{\"id\":\"MultiHelper\",\"min_version\":\"0.0.0\"}]}"),
    ("MultiHelper.json",
     "{\"id\":\"MultiHelper\",\"name\":\"兼容助手\",\"version\":\"v0.0.0\"}"));
MakeMod("NeedsMultiHelper",
    "{\"id\":\"needsmultihelper\",\"name\":\"需要助手\",\"version\":\"1.0.0\"," +
    "\"dependencies\":[{\"id\":\"MultiHelper\",\"min_version\":\"1.0.0\"}]}");

var multi = ModScanner.Scan();
var multiLib = multi.First(m => m.DirName == "MultiLib.v3.4.8");
var needsHelper = multi.First(m => m.DirName == "NeedsMultiHelper");
Check("主清单按文件名优先（不被字母序带偏）",
      multiLib.DisplayName == "多模块库" && multiLib.Version == "v3.4.8",
      multiLib.DisplayName + " " + multiLib.Version);
Check("目录内子模块 id 全部登记",
      multiLib.ProvidedModules.ContainsKey("MultiLib")
      && multiLib.ProvidedModules.ContainsKey("MultiHelper"),
      string.Join(",", multiLib.ProvidedIds));
Check("自己带的前置不再误报缺失",
      !multiLib.MissingDeps.Contains("MultiHelper") && multiLib.SatisfiedDeps.Contains("MultiHelper"),
      "missing=" + string.Join(",", multiLib.MissingDeps));
Check("自己带的前置不会被当成循环依赖",
      multiLib.CyclicDeps.Count == 0, string.Join(",", multiLib.CyclicDeps));
Check("目录内子模块可被别人依赖（不算缺失）",
      needsHelper.MissingDeps.Count == 0, string.Join(",", needsHelper.MissingDeps));
Check("子模块版本用自己的版本号判定（v0.0.0 < 1.0.0 应报过低）",
      needsHelper.VersionMismatchDeps.Count == 1,
      string.Join(",", needsHelper.VersionMismatchDeps));
Check("一键勾选不再把自带前置当成未满足",
      ModPrerequisiteService.FindUnmet(multiLib, multi).Count == 0,
      string.Join(",", ModPrerequisiteService.FindUnmet(multiLib, multi).Select(u => u.DepId)));

Directory.Delete(Path.Combine(Paths.ModsDir, "MultiLib.v3.4.8"), true);
Directory.Delete(Path.Combine(Paths.ModsDir, "NeedsMultiHelper"), true);

Console.WriteLine("\n[1.2.0 · 用户数据备份与恢复]");
string[] ZipNames(string p)
{
    using var z = ZipFile.OpenRead(p);
    return z.Entries.Select(e => e.FullName).ToArray();
}

var savesRoot = Path.Combine(samples, "saves_root");
Directory.CreateDirectory(Path.Combine(savesRoot, "123456"));
File.WriteAllText(Path.Combine(savesRoot, "123456", "profile.save"), "SAVE_A", Encoding.UTF8);
UserDataBackupService.SavesRoot = savesRoot;

var sentinelExe = Path.Combine(root, "SlayTheSpire2.exe");
File.WriteAllText(sentinelExe, "GAME_EXE_SENTINEL", Encoding.UTF8);
File.WriteAllText(Paths.ConfigPath, "{\"ThemeAccent\":\"blue\"}", Encoding.UTF8);
var modSentinel = Path.Combine(Paths.ModsDir, "BaseLib", "sentinel.txt");
File.WriteAllText(modSentinel, "MOD_V1", Encoding.UTF8);

var backup = UserDataBackupService.Export();
Check("用户数据备份导出成功", backup.Ok && File.Exists(backup.Path));
Check("备份包可被识别", UserDataBackupService.IsBackup(backup.Path));
var backupNames = ZipNames(backup.Path);
Check("备份含 mods / 配置 / 存档 / 清单",
      backupNames.Any(n => n.StartsWith("mods/"))
      && backupNames.Contains("launcher_config.json")
      && backupNames.Any(n => n.StartsWith("saves/"))
      && backupNames.Contains("manifest.json"));

File.WriteAllText(modSentinel, "MOD_V2", Encoding.UTF8);
File.WriteAllText(Paths.ConfigPath, "{\"ThemeAccent\":\"amber\"}", Encoding.UTF8);
File.WriteAllText(Path.Combine(savesRoot, "123456", "profile.save"), "SAVE_B", Encoding.UTF8);
var restored = UserDataBackupService.Restore(backup.Path);
Check("用户数据恢复成功", restored.Ok);
Check("恢复后 Mod 文件还原", File.ReadAllText(modSentinel) == "MOD_V1");
Check("恢复后配置还原", File.ReadAllText(Paths.ConfigPath).Contains("blue"));
Check("恢复后存档还原",
      File.ReadAllText(Path.Combine(savesRoot, "123456", "profile.save")) == "SAVE_A");
Check("恢复不触碰游戏本体文件", File.ReadAllText(sentinelExe) == "GAME_EXE_SENTINEL");
Check("恢复前自动留了新备份", UserDataBackupService.ListBackups().Count >= 2);

var evilBackup = Path.Combine(samples, "evil_backup.zip");
using (var z = ZipFile.Open(evilBackup, ZipArchiveMode.Create))
{
    using (var w = new StreamWriter(z.CreateEntry("manifest.json").Open()))
        w.Write("{\"kind\":\"sts2_launcher_userdata\"}");
    using (var w = new StreamWriter(z.CreateEntry("mods/../../evil.txt").Open()))
        w.Write("x");
}
Check("路径穿越备份包被拒绝", !UserDataBackupService.Restore(evilBackup).Ok);
Check("非备份包被拒绝", !UserDataBackupService.IsBackup(zipPath));

Console.WriteLine("\n[1.3.0 · 启动参数透传]");
var argCfg = new LauncherConfig();
Check("空参数时不改变默认启动行为",
      LaunchArguments.Build(argCfg, true, false).Count == 0 && argCfg.ExtraArguments == "");
argCfg.RenderingDriver = "vulkan";
Check("渲染驱动仍占前两个参数",
      LaunchArguments.Build(argCfg, true, false).SequenceEqual(new[] { "--rendering-driver", "vulkan" }));
Check("原版 nomods 仍排在透传参数之前",
      LaunchArguments.Build(argCfg, false, true)
          .SequenceEqual(new[] { "--rendering-driver", "vulkan", "nomods" }));
argCfg.ExtraArguments = "--verbose --log-file \"my log.txt\"";
var built = LaunchArguments.Build(argCfg, false, true);
Check("透传参数逐项进入参数表，引号内空格不被拆开",
      built.Count == 6 && built[3] == "--verbose" && built[4] == "--log-file"
      && built[5] == "my log.txt");
Check("Parse 空串 / 纯空白返回空",
      LaunchArguments.Parse("").Count == 0 && LaunchArguments.Parse("   ").Count == 0);
Check("Parse 支持引号内空格与转义引号",
      LaunchArguments.Parse("--x \"a b\" \"q\\\"z\"")
          .SequenceEqual(new[] { "--x", "a b", "q\"z" }));

Console.WriteLine("\n[1.3.0 · 内置日志面板]");
var sampleLines = new[]
{
    "[INFO] mod A loaded", "[ERROR] Mod B failed", "[INFO] nothing", "[WARN] mod C skipped"
};
Check("日志过滤大小写不敏感", LogViewer.Filter(sampleLines, "MOD").Length == 3);
Check("空关键字返回全部行",
      LogViewer.Filter(sampleLines, "").Length == 4
      && LogViewer.Filter(sampleLines, "  ").Length == 4);
Check("无匹配时给出占位文案", LogViewer.Render(sampleLines, "ghost").Contains("没有匹配的行"));
var errorView = LogViewer.Render(sampleLines, "ERROR");
Check("渲染只保留匹配行", errorView.Contains("Mod B failed") && !errorView.Contains("mod A loaded"));
var longView = LogViewer.Render(Enumerable.Range(1, 20).Select(i => "line " + i), "", 5);
Check("超长日志只保留最后 N 行", longView.Contains("line 20") && !longView.Contains("line 14"));
var tailFile = Path.Combine(samples, "tail.log");
File.WriteAllLines(tailFile, Enumerable.Range(1, 10).Select(i => "L" + i));
Check("ReadTail 取最后 N 行", LogViewer.ReadTail(tailFile, 3).SequenceEqual(new[] { "L8", "L9", "L10" }));
Check("日志不存在时返回空", LogViewer.ReadTail(Path.Combine(samples, "nope.log")).Length == 0);
var crashDir = Path.Combine(samples, "crashlogs");
Directory.CreateDirectory(crashDir);
File.WriteAllText(Path.Combine(crashDir, "crash_1.log"), "x");
File.WriteAllText(Path.Combine(crashDir, "godot.log"), "y");
Check("崩溃日志收集只挑 crash / dump",
      LogViewer.FindCrashLogs(crashDir).Length == 1
      && LogViewer.FindCrashLogs(crashDir)[0].Contains("crash_1.log"));
Check("崩溃列表渲染含文件名",
      LogViewer.RenderCrashList(LogViewer.FindCrashLogs(crashDir)).Contains("crash_1.log"));

Console.WriteLine("\n[1.3.0 · 本地 Mod 清单比对]");
var catalogA = new List<ModItem>
{
    new() { DirName = "A", ModId = "a", DisplayName = "Mod A", Version = "1.0.0" },
    new() { DirName = "B", ModId = "b", DisplayName = "Mod B", Version = "2.0.0" },
    new() { DirName = "C", ModId = "c", DisplayName = "Mod C", Version = "3.0.0" }
};
var catalogB = new List<CatalogEntry>
{
    new("a", "Mod A", "1.1.0"),
    new("b", "Mod B", "2.0.0"),
    new("d", "Mod D", "4.0.0")
};
var diffs = LocalModCatalog.Compare(catalogA, catalogB);
Check("同 ModId 不同 Version 被列出",
      diffs.Any(d => d.ModId == "a" && d.Kind == CatalogDiffKind.VersionChanged));
Check("相同版本判为 Same", diffs.Any(d => d.ModId == "b" && d.Kind == CatalogDiffKind.Same));
Check("仅已装 / 仅参考都能列出",
      diffs.Any(d => d.ModId == "c" && d.Kind == CatalogDiffKind.OnlyInstalled)
      && diffs.Any(d => d.ModId == "d" && d.Kind == CatalogDiffKind.OnlyReference));
Check("差异排在相同项之前", diffs[0].Kind != CatalogDiffKind.Same);
var catalogReport = LocalModCatalog.Render(diffs, "sample.json");
Check("报告含版本差异与只读声明",
      catalogReport.Contains("1.0.0") && catalogReport.Contains("没有写入任何文件"));
var jsonCatalog = Path.Combine(samples, "catalog.json");
File.WriteAllText(jsonCatalog,
    "{\"mods\":[{\"id\":\"a\",\"name\":\"Mod A\",\"version\":\"9.9.9\"}," +
    "{\"mod_id\":\"z\",\"display_name\":\"Zed\",\"mod_version\":\"1.2\"}]}", Encoding.UTF8);
var parsedCatalog = LocalModCatalog.ReadCatalogFile(jsonCatalog);
Check("清单 JSON 兼容 mods 数组与字段别名",
      parsedCatalog.Count == 2 && parsedCatalog[0].Id == "a" && parsedCatalog[0].Version == "9.9.9"
      && parsedCatalog[1].Id == "z" && parsedCatalog[1].Name == "Zed");
var arrCatalog = Path.Combine(samples, "catalog_array.json");
File.WriteAllText(arrCatalog, "[{\"id\":\"a\",\"version\":\"1.0.0\"}]", Encoding.UTF8);
Check("清单 JSON 也支持顶层数组", LocalModCatalog.ReadCatalogFile(arrCatalog).Count == 1);
var refDir = Path.Combine(samples, "ref_mods");
Directory.CreateDirectory(Path.Combine(refDir, "RefA"));
File.WriteAllText(Path.Combine(refDir, "RefA", "refa.json"),
    "{\"id\":\"refa\",\"name\":\"Ref A\",\"version\":\"2.0.0\"}", Encoding.UTF8);
var scannedRef = LocalModCatalog.ScanDirectory(refDir);
Check("ScanDirectory 复用 Identify 只读扫描本地目录",
      scannedRef.Count == 1 && scannedRef[0].Id == "refa" && scannedRef[0].Version == "2.0.0");
var beforeFiles = Directory.GetFiles(samples, "*", SearchOption.AllDirectories).OrderBy(x => x).ToArray();
var compared = LocalModCatalog.Compare(catalogA, parsedCatalog);
var afterFiles = Directory.GetFiles(samples, "*", SearchOption.AllDirectories).OrderBy(x => x).ToArray();
Check("比对前后不新增/删除任何文件", beforeFiles.SequenceEqual(afterFiles));
Check("比对不改写已装清单对象",
      compared.Count > 0 && catalogA.Count == 3 && catalogA[0].Version == "1.0.0");

// ===== 1.3.1 · 内存分配（手动 / 自动）=====
Check("自动模式不启用手动内存上限", !MemoryLimitJob.IsEnabled("auto", 4096));
Check("手动模式且上限大于 0 才启用", MemoryLimitJob.IsEnabled("manual", 4096));
Check("手动模式但上限为 0 不启用", !MemoryLimitJob.IsEnabled("manual", 0));
Check("MB 转字节：4096 MB = 4294967296", MemoryLimitJob.BytesFromMb(4096) == new UIntPtr(4294967296UL));
Check("MB 转字节：0 / 负数返回 Zero（不限制）",
      MemoryLimitJob.BytesFromMb(0) == UIntPtr.Zero && MemoryLimitJob.BytesFromMb(-100) == UIntPtr.Zero);
Check("MB 转字节：超大值被封顶不溢出",
      MemoryLimitJob.BytesFromMb(2000000) == new UIntPtr(1024UL * 1024UL * 1024UL * 1024UL));
// 集成校验：对真实存活进程施加上限，验证 Job Object 真正建立（仅 Windows）
if (OperatingSystem.IsWindows())
{
    using var tmp = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
        { UseShellExecute = false, CreateNoWindow = true })
        ?? throw new InvalidOperationException("无法启动测试进程");
    bool alive = false;
    for (int i = 0; i < 20; i++)
    {
        try { alive = !tmp.HasExited; } catch { }
        if (alive) break;
        System.Threading.Thread.Sleep(50);
    }
    var applied = MemoryLimitJob.Apply(tmp, 2048);
    Check("Apply 对真实进程建立 Job Object 句柄（进程存活时）",
          alive && applied.Ok && applied.Handle != IntPtr.Zero);
    MemoryLimitJob.Close(applied.Handle);
    try { if (!tmp.HasExited) tmp.Kill(); } catch { }
}

// ===== 1.3.2 · 游戏启动时调用命令 =====
Check("启动命令为空时返回 null（不调用）", GameLauncher.BuildLaunchCommandStartInfo("") == null);
Check("启动命令为纯空白时返回 null", GameLauncher.BuildLaunchCommandStartInfo("   ") == null);
var cmdPsi = GameLauncher.BuildLaunchCommandStartInfo("echo hello");
Check("启动命令非空时构造 cmd /c 无窗口启动信息",
      cmdPsi != null && cmdPsi.FileName == "cmd.exe" && cmdPsi.Arguments == "/c echo hello"
      && !cmdPsi.UseShellExecute && cmdPsi.CreateNoWindow);

// ===== 1.3.3 · 游戏本体拖放导入（压缩包 / 文件夹）=====
Console.WriteLine("\n[1.3.3 · 游戏本体拖放导入]");
var notAGame = Path.Combine(samples, "NotAGameFolder");
Directory.CreateDirectory(notAGame);
File.WriteAllText(Path.Combine(notAGame, "readme.txt"), "not a game", Encoding.UTF8);
var rNoExe = GamePackageService.InstallFromFolder(notAGame, out var pkgNoExe);
Check("文件夹不含 SlayTheSpire2.exe 时拒绝导入",
      !rNoExe.Ok && rNoExe.Message.Contains("SlayTheSpire2.exe"));

var rMissing = GamePackageService.InstallFromFolder(Path.Combine(samples, "does_not_exist_xyz"), out var pkgMissing);
Check("不存在的文件夹拒绝导入（不抛异常）", !rMissing.Ok);

// 守卫：不能把游戏目录自身（或其子目录）拖进来导入，避免自我覆盖
var selfPkg = Path.Combine(samples, "SelfPkg");
Directory.CreateDirectory(selfPkg);
File.WriteAllText(Path.Combine(selfPkg, "SlayTheSpire2.exe"), "FAKE", Encoding.UTF8);
var rSelf = GamePackageService.InstallFromFolder(selfPkg, out var pkgSelf);
Check("把游戏目录自身（子目录）拖入时被守卫拒绝",
      !rSelf.Ok && rSelf.Message.Contains("自身"));
try { Directory.Delete(selfPkg, true); } catch { }

// 压缩包不含本体 exe 时拒绝（验证重构后的 Install 仍先校验再安装，并清理临时目录）
var badGameZip = Path.Combine(samples, "notgame.zip");
using (var z = ZipFile.Open(badGameZip, ZipArchiveMode.Create))
    using (var w = new StreamWriter(z.CreateEntry("random.txt").Open())) w.Write("x");
var rBadZip = GamePackageService.Install(badGameZip, out var pkgBadZip);
Check("非本体压缩包（无 exe）被拒绝，且不写入游戏根",
      !rBadZip.Ok && !File.Exists(Path.Combine(root, "random.txt")));

Console.WriteLine("\n[1.3.4 · 导入错误自动分析]");
// 用真实业务里会产生的错误消息，验证分析器能正确归类并给出非空建议
void AnalyzeAndCheck(string tag, string raw, string expectCauseKeyword, bool expectIsError)
{
    var a = ImportErrorAnalyzer.Analyze(raw, "测试");
    Check($"分析[{tag}] 归类正确", a.Cause.Contains(expectCauseKeyword) && a.IsError == expectIsError);
    Check($"分析[{tag}] 建议非空", a.Suggestions.Count > 0);
}
AnalyzeAndCheck("文件被占用", "导入失败：文件“a.dll”正由另一进程使用。", "占用", true);
AnalyzeAndCheck("权限不足", "导入失败：拒绝访问。", "权限", true);
AnalyzeAndCheck("缺少7z", "要导入 rar / 7z 本体包，需要 launcher_tools\\7z.exe，但它不存在。", "7z", true);
AnalyzeAndCheck("不是本体", "拖入的文件夹里找不到 SlayTheSpire2.exe，不能当作游戏本体导入。", "本体", true);
AnalyzeAndCheck("压缩包损坏", "导入失败：End of Central Directory record could not be found。", "损坏", true);
AnalyzeAndCheck("不支持类型", "不支持的类型（只接受文件夹 / .zip / .rar / .7z / .pck / .dll / .json）", "不支持", true);
AnalyzeAndCheck("空包/危险路径", "已拒绝：里面没有文件", "拒绝", true);
AnalyzeAndCheck("Mod缺清单(警告)", "导入成功，但缺少 <mod_id>.json 清单，游戏不会识别", "清单", false);
AnalyzeAndCheck("已跳过(提示)", "已跳过：已安装更高版本 1.0.0，未替换", "跳过", false);
AnalyzeAndCheck("未知错误兜底", "某个完全不认识的奇怪错误 xyzqwerty", "未知", true);
// 中文 / 英文混合关键词都能命中（权限的英文形式）
AnalyzeAndCheck("英文拒绝访问", "Import failed: Access is denied", "权限", true);

Console.WriteLine("\n[1.3.5 · 游戏崩溃自动分析]");
// 非崩溃上下文不产生分析
Check("非崩溃上下文返回 null", GameCrashAnalyzer.Analyze(new GameCrashContext { Crashed = false }) == null);

// 回归：Sentry 每次运行都有 level=fatal 的会话 event，但正常退出不应判为崩溃
var sentryTestRoot = Path.Combine(samples, "sentry_probe");
var sessionRun = Path.Combine(sentryTestRoot, "session_only.run");
Directory.CreateDirectory(sessionRun);
File.WriteAllText(Path.Combine(sessionRun, "__sentry-event"),
    "event_id level fatal platform native release v0.113.0 sdk sentry.native.godot", Encoding.UTF8);
File.WriteAllText(Path.Combine(sessionRun, "__sentry-breadcrumb1"),
    "Steamworks shutdown; FMOD released; Godot quit normally", Encoding.UTF8);
var beforeSession = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var normalCtx = GameLauncher.BuildCrashContext(0, true, beforeSession, DateTime.UtcNow.AddMinutes(-1), sentryTestRoot);
Check("正常退出(码0+仅会话event)不判崩溃", !normalCtx.Crashed && normalCtx.NewSentryRuns.Count == 0);
// 非零退出码 → 判崩溃（breadcrumb 只是证据，不是判据）
var crashRun = Path.Combine(sentryTestRoot, "real_crash.run");
Directory.CreateDirectory(crashRun);
File.WriteAllText(Path.Combine(crashRun, "__sentry-event"), "event_id level fatal", Encoding.UTF8);
File.WriteAllText(Path.Combine(crashRun, "__sentry-breadcrumb1"),
    "System.TypeLoadException: Could not load type 'SingletonModel'", Encoding.UTF8);
var crashCtxProbe = GameLauncher.BuildCrashContext(1, true, beforeSession, DateTime.UtcNow.AddMinutes(-1), sentryTestRoot);
Check("非零退出码判崩溃并保留证据", crashCtxProbe.Crashed && crashCtxProbe.NewSentryRuns.Count >= 1);

// 回归：真实案例——JmcModLib 退出时访问已释放控件，游戏捕获后照常以 0 退出。
// 旧规则看到 breadcrumb 里的 Exception 就弹「崩溃分析」，正常关游戏也中招。
var benignRun = Path.Combine(sentryTestRoot, "benign_mod_exception.run");
Directory.CreateDirectory(benignRun);
File.WriteAllText(Path.Combine(benignRun, "__sentry-event"), "event_id level fatal", Encoding.UTF8);
File.WriteAllText(Path.Combine(benignRun, "__sentry-breadcrumb1"),
    "category Exception level fatal message Attempt by method 'JmcModLib.Config.UI.ModSettingsPanel.RebuildContent()' "
    + "to access field NSettingsPanel._firstControl failed.", Encoding.UTF8);
var benignCtx = GameLauncher.BuildCrashContext(0, true, beforeSession, DateTime.UtcNow.AddMinutes(-1), sentryTestRoot);
Check("退出码 0：Mod 非致命异常不判崩溃", !benignCtx.Crashed);
Check("退出码 0：异常 breadcrumb 仍保留供日志备查", benignCtx.NewSentryRuns.Count >= 1);
Check("退出码 0：即便有 TypeLoadException 文本也不弹窗",
      !GameLauncher.BuildCrashContext(0, true, beforeSession, DateTime.UtcNow.AddMinutes(-1), sentryTestRoot).Crashed);
Check("退出码未知时仍退回 breadcrumb 证据",
      GameLauncher.BuildCrashContext(null, true, beforeSession, DateTime.UtcNow.AddMinutes(-1), sentryTestRoot).Crashed);

// 用临时 sentry 目录模拟一次真实 fatal 记录，验证归类与证据提取
var sentryRunFake = Path.Combine(samples, "sentry_run_fake");
Directory.CreateDirectory(sentryRunFake);
File.WriteAllText(Path.Combine(sentryRunFake, "__sentry-event"),
    "\uFFFD\uFFFDlevel\uFFFDfatal\uFFFDrelease\uFFFDv0.113.0", Encoding.UTF8);
File.WriteAllText(Path.Combine(sentryRunFake, "__sentry-breadcrumb1"),
    "message\uFFFDUnable to load one or more of the requested types.\n"
    + "Could not load type 'MegaCrit.Sts2.Core.Models.SingletonModel' from assembly 'sts2'.\n"
    + "System.TypeLoadException: Method 'SelectCharacter' in type 'BaseLib.BaseLibScenes.X' from assembly 'BaseLib'.\n"
    + "---> System.InvalidOperationException: RitsuLib runtime initialization did not complete.\n",
    Encoding.UTF8);
var crashCtx = new GameCrashContext
{
    Crashed = true, ExitCode = -1, Modded = true,
    NewSentryRuns = new List<string> { sentryRunFake }, StartedUtc = DateTime.UtcNow
};
var crashAnalysis = GameCrashAnalyzer.Analyze(crashCtx);
Check("类型加载失败归类为版本不兼容", crashAnalysis != null
      && crashAnalysis.Cause.Contains("不兼容") && crashAnalysis.Suggestions.Count > 0);
Check("崩溃分析提取出错误证据", crashAnalysis != null
      && crashAnalysis.Evidence.Any(e => e.Contains("TypeLoadException") || e.Contains("Could not load type")));
Check("崩溃分析识别可疑 Mod（BaseLib/RitsuLib）", crashAnalysis != null
      && crashAnalysis.SuspectMods.Any(m => m.Contains("BaseLib") || m.Contains("RitsuLib")));

// AmbiguousMatch 冲突归类
var conflictDir = Path.Combine(samples, "sentry_run_conflict");
Directory.CreateDirectory(conflictDir);
File.WriteAllText(Path.Combine(conflictDir, "__sentry-event"), "level fatal", Encoding.UTF8);
File.WriteAllText(Path.Combine(conflictDir, "__sentry-breadcrumb1"),
    "message System.Reflection.AmbiguousMatchException: Ambiguous match found for 'GenerateRooms'.\n", Encoding.UTF8);
var conflictAnalysis = GameCrashAnalyzer.Analyze(new GameCrashContext
{
    Crashed = true, ExitCode = 1, Modded = true,
    NewSentryRuns = new List<string> { conflictDir }
});
Check("AmbiguousMatch 归类为版本不兼容", conflictAnalysis != null && conflictAnalysis.Cause.Contains("不兼容"));

// 纯文本行提取：按关键字筛选、去 msgpack 噪声
var extractFile = Path.Combine(samples, "breadcrumb_fake");
File.WriteAllText(extractFile,
    "junk line without meaning\n"
    + "\uFFFDmessage\uFFFDNullReferenceException: object reference not set\n", Encoding.UTF8);
var extracted = GameCrashAnalyzer.ExtractErrorLines(extractFile);
Check("提取错误行按关键字命中", extracted.Any(l => l.Contains("NullReferenceException")));
Check("提取错误行忽略无关行", !extracted.Any(l => l.StartsWith("junk")));

// 回归：只识别并标记「前置库 Mod」，普通 Mod 不进结论；Harmony 是框架绝不算
var realEvidence = new List<string>
{
    "[INFO] [DanmakuSpire] [Harmony] 补丁安装失败，其他补丁继续：CharacterPreselectedPatch",
    "[ERROR] [Watcher] Harmony patch failed for WatcherCharSelectBgPatch: Parameter \"characterModel\" not found",
    "[ERROR] Harmony patch failed for X: Could not load type 'MegaCrit.Sts2.Core.Entities.Multiplayer.LobbyPlayer'",
    "A Task's exception was not observed. (The type initializer for 'Loadout.Services.Compatibility.Sts2Compatibility' threw an exception.)",
    "Mod MomoLib does not declare min game version",
    "'RitsuLib' runtime initialization did not complete",
    "System.TypeLoadException: Method 'SelectCharacter' in type 'BaseLib.BaseLibScenes.X' from assembly 'BaseLib, Version=3.4.7.0'",
    "[ERROR] [HonkaiLib] Harmony patch failed",
    "[ERROR] [JmcModLib] initializer exception",
    "[ERROR] [MinionLib] init failure",
    "[ERROR] [Patchoulib] patch failed",
};
var realCtx = new GameCrashContext
{
    PrerequisiteMods = new List<string> { "BaseLib.v3.4.8", "RitsuLib 0.107.1", "MomoLib",
                                          "JmcModLib", "HonkaiLib", "MinionLib_2", "Patchoulib1.8" }
};
var realSuspects = GameCrashAnalyzer.DetectSuspectMods(realEvidence, realCtx);
Check("Harmony 不被误判为可疑 Mod", !realSuspects.Any(m => m.Equals("Harmony", StringComparison.OrdinalIgnoreCase)));
Check("自动识别所有前置库(BaseLib/RitsuLib/MomoLib/HonkaiLib/JmcModLib/MinionLib/Patchoulib)",
      new[] { "BaseLib", "RitsuLib", "MomoLib", "HonkaiLib", "JmcModLib", "MinionLib", "Patchoulib" }
          .All(n => realSuspects.Contains(n)), string.Join(",", realSuspects));
Check("普通 Mod(DanmakuSpire/Watcher/Loadout)不进结论",
      !realSuspects.Any(m => new[] { "DanmakuSpire", "Watcher", "Loadout" }.Contains(m, StringComparer.OrdinalIgnoreCase)),
      string.Join(",", realSuspects));
Check("引擎与日志级别不被误判", !realSuspects.Any(m =>
      new[] { "System", "MegaCrit", "sts2", "INFO", "ERROR", "Task", "Exception" }.Contains(m, StringComparer.OrdinalIgnoreCase)));
// 前置名归一化：带版本号/点号的目录名取开头的 Lib 名
Check("前置名归一化(带版本号)", GameCrashAnalyzer.NormalizePrereqName("BaseLib.v3.4.8") == "BaseLib"
      && GameCrashAnalyzer.NormalizePrereqName("RitsuLib 0.107.1") == "RitsuLib");

Console.WriteLine("\n[前置库自动标记(按名字)]");
// 名字带 Lib 的前置库即使没被任何清单声明依赖，也要被标记
var libByName = new List<ModItem>
{
    new ModItem { DirName = "JmcModLib", DisplayName = "JmcModLib", ModId = "jmcmodlib", IsEnabled = true },
    new ModItem { DirName = "MinionLib_2", DisplayName = "MinionLib", ModId = "minionlib", IsEnabled = true },
    new ModItem { DirName = "MomoLib", DisplayName = "MomoLib", ModId = "MomoLib", IsEnabled = true },
    new ModItem { DirName = "HonkaiLib", DisplayName = "HonkaiLib", ModId = "HonkaiLib", IsEnabled = true },
    new ModItem { DirName = "HarmonyLib", DisplayName = "HarmonyLib", ModId = "harmonylib", IsEnabled = true },
    new ModItem { DirName = "普通Mod", DisplayName = "普通Mod", ModId = "normalmod", IsEnabled = true },
    new ModItem { DirName = "DanmakuSpire", DisplayName = "DanmakuSpire", ModId = "danmaku", IsEnabled = true },
};
var marked = ModLoadOrder.Apply(libByName);
ModItem FindByDir(string d) => marked.First(m => m.DirName == d);
Check("JmcModLib/MinionLib/MomoLib/HonkaiLib 按名字标为前置库",
      FindByDir("JmcModLib").IsLibraryByName && FindByDir("MinionLib_2").IsLibraryByName
      && FindByDir("MomoLib").IsLibraryByName && FindByDir("HonkaiLib").IsLibraryByName);
Check("IsPrerequisite 覆盖名字识别且徽章显示",
      FindByDir("JmcModLib").IsPrerequisite && FindByDir("JmcModLib").HasBadges
      && FindByDir("JmcModLib").LoadOrderHint.Contains("命名惯例"));
Check("HarmonyLib 框架不被误标", !FindByDir("HarmonyLib").IsPrerequisite);
Check("普通 Mod / DanmakuSpire 不被误标",
      !FindByDir("普通Mod").IsPrerequisite && !FindByDir("DanmakuSpire").IsPrerequisite);
// 真实被依赖的前置库：IsDependency 仍成立、文案仍是「被谁声明」
var depPair = new List<ModItem>
{
    new ModItem { DirName = "BaseLib", DisplayName = "BaseLib", ModId = "baselib", IsEnabled = true },
    new ModItem { DirName = "SomeMod", DisplayName = "SomeMod", ModId = "somemod", IsEnabled = true,
                  Dependencies = new List<string> { "baselib" } },
};
var depMarked = ModLoadOrder.Apply(depPair);
var baseItem = depMarked.First(m => m.DirName == "BaseLib");
Check("被声明依赖的前置库仍标 IsDependency 且文案正确",
      baseItem.IsDependency && baseItem.DependedOnBy.Contains("SomeMod")
      && baseItem.LoadOrderHint.Contains("声明为前置"));

Console.WriteLine("\n[勾选 Mod 前置提示]");
// 前置未安装 → 未满足且不可一键勾选
var modWant = M("WantMod", "wantmod", "baselib");
Check("前置提示开关默认关闭", !ConfigService.Load().WarnMissingPrereq);
var noneUnmet = ModPrerequisiteService.FindUnmet(modWant, new List<ModItem>());
Check("前置未安装：未满足且不可一键勾选",
      noneUnmet.Count == 1 && noneUnmet[0].DepId == "baselib"
      && noneUnmet[0].Installed == null && !noneUnmet[0].CanEnable
      && noneUnmet[0].StatusText.Contains("未安装"));
// 前置已装但禁用 → 未满足但可一键勾选
var baseDisabled = new ModItem { DirName = "BaseLib", ModId = "baselib", DisplayName = "BaseLib", IsEnabled = false };
var disabledUnmet = ModPrerequisiteService.FindUnmet(modWant, new List<ModItem> { baseDisabled });
Check("前置被禁用：未满足且可一键勾选",
      disabledUnmet.Count == 1 && disabledUnmet[0].CanEnable && disabledUnmet[0].Installed == baseDisabled
      && disabledUnmet[0].StatusText.Contains("禁用"));
// 前置已启用 → 满足，不提示
var baseEnabled = new ModItem { DirName = "BaseLib", ModId = "baselib", DisplayName = "BaseLib", IsEnabled = true };
Check("前置已启用：不再提示", ModPrerequisiteService.FindUnmet(modWant, new List<ModItem> { baseEnabled }).Count == 0);
// 用目录名兜底匹配（前置没写 id）
var modWantDir = M("WantMod", "wantmod", "BaseLib");
var byDirUnmet = ModPrerequisiteService.FindUnmet(modWantDir, new List<ModItem> { baseEnabled });
Check("前置用目录名也能匹配到已启用项", byDirUnmet.Count == 0);

Console.WriteLine("\n[Mod 下载页]");
Check("四线路站名", ModDownloadService.SourceName(ModSource.ThreeDM) == "3DM"
      && ModDownloadService.SourceName(ModSource.Apricity) == "尖塔补给站"
      && ModDownloadService.SourceName(ModSource.WanJia) == "玩家动力"
      && ModDownloadService.SourceName(ModSource.Nexus) == "Nexus Mods");
var card = new ModCardItem { Name = "BaseLib", Downloads = 123456 };
Check("卡片下载数上万换算", card.DownloadsText.Contains("万") && card.Initial == "B");
Check("卡片空名占位", new ModCardItem().Initial == "?");
// Nexus 无 key 时降级为提示而非异常
var nexusNoKey = await ModDownloadService.FetchAsync(ModSource.Nexus, 1, "", "");
Check("Nexus 无 key 返回友好提示", !nexusNoKey.Ok && nexusNoKey.Message.Contains("API Key"));
// 配置模型能正确承载 key 字段（用临时配置路径，不依赖生产配置、不打印 key 内容）
var keyCfg = new LauncherConfig { NexusApiKey = "test-key-value" };
var keyJson = System.Text.Json.JsonSerializer.Serialize(keyCfg);
Check("配置模型含 NexusApiKey 字段", keyJson.Contains("NexusApiKey") && keyJson.Contains("test-key-value"));
Check("详情简介清洗 HTML/BBCode",
      ModDownloadService.CleanText("<p>简介</p><br/>第二行 [url=https://x]链接[/url]") == "简介\n第二行 链接");
// Nexus / 玩家动力无公开下载接口 → 应走浏览器兜底（不发网络请求，纯逻辑）
var dlNexus = await ModDownloadService.DownloadAsync(new ModCardItem { Name="x", Source=ModSource.Nexus, Id="1" }, "");
var dlWanJia = await ModDownloadService.DownloadAsync(new ModCardItem { Name="x", Source=ModSource.WanJia, Id="1" }, "");
Check("Nexus/玩家动力下载走浏览器兜底", dlNexus.NeedBrowser && dlWanJia.NeedBrowser);
Check("下载配置默认不启用", !new LauncherConfig().DownloadEnableByDefault);
Check("头图显示方式默认正常", new LauncherConfig().DetailHeroMode == "normal");
// 已下载标记：名称规范化匹配
Check("已下载标记-规范化匹配",
      InstalledNameMatcher.Matches("Cool Mod v1.2", new[] { "CoolMod_v1.2", "Other" }));
Check("已下载标记-不匹配",
      !InstalledNameMatcher.Matches("Totally Different", new[] { "CoolMod" }));
Check("已下载标记-中文匹配",
      InstalledNameMatcher.Matches("中文 Mod！", new[] { "中文Mod" }));

// Mod 类型标签自动识别
{
    string artDir = Path.Combine(Path.GetTempPath(), "sts2_t_art_" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(artDir);
    for (int i = 0; i < 6; i++) File.WriteAllText(Path.Combine(artDir, $"img{i}.png"), "x");
    File.WriteAllText(Path.Combine(artDir, "mod.json"), "{}");
    File.WriteAllText(Path.Combine(artDir, "readme.txt"), "x");
    Check("美化包识别-散落图片为主", ModScanner.DetectArtMod(artDir));
    Directory.Delete(artDir, true);

    string codeDir = Path.Combine(Path.GetTempPath(), "sts2_t_code_" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(codeDir);
    for (int i = 0; i < 10; i++) File.WriteAllText(Path.Combine(codeDir, $"s{i}.cs"), "x");
    File.WriteAllText(Path.Combine(codeDir, "mod.json"), "{}");
    Check("美化包识别-散落代码为主", !ModScanner.DetectArtMod(codeDir));
    Directory.Delete(codeDir, true);

    // 贴图打进 pck 的真实形态：目录里 0 张图，pck 里几十 MB 的 .ctex
    string pckArt = Path.Combine(Path.GetTempPath(), "sts2_t_pckart_" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(pckArt);
    File.WriteAllText(Path.Combine(pckArt, "Skin.dll"), "x");
    var artEntries = new List<(string, long)>();
    for (int i = 0; i < 30; i++)
        artEntries.Add(($".godot/imported/card_art_{i}.png-{i:x}.ctex", 1024 * 1024));
    WriteFakePck(Path.Combine(pckArt, "Skin.pck"), artEntries);
    Check("美化包识别-pck 贴图为主", ModScanner.DetectArtMod(pckArt));
    Check("美化包识别-pck 贴图为主(名称无关)", ModScanner.DetectArtMod(pckArt, "Whatever", ""));
    Directory.Delete(pckArt, true);

    // 功能 Mod 的真实形态：大 dll + pck 里几百个脚本，图片只是零头
    string pckCode = Path.Combine(Path.GetTempPath(), "sts2_t_pckcode_" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(pckCode);
    File.WriteAllBytes(Path.Combine(pckCode, "Big.dll"), new byte[3 * 1024 * 1024]);
    var codeEntries = new List<(string, long)>();
    for (int i = 0; i < 200; i++) codeEntries.Add(($"src/Script{i}.cs", 4096));
    for (int i = 0; i < 20; i++) codeEntries.Add(($".godot/imported/icon_{i}.png-{i:x}.ctex", 100 * 1024));
    WriteFakePck(Path.Combine(pckCode, "Big.pck"), codeEntries);
    Check("美化包识别-pck 代码为主", !ModScanner.DetectArtMod(pckCode));
    // 名字带「美化」也不能把功能 Mod 判成美化包（关键词只是加分项，压不过代码量）
    Check("美化包识别-关键词压不过代码量", !ModScanner.DetectArtMod(pckCode, "美化增强", ""));
    Directory.Delete(pckCode, true);

    // 解析器本身：非 pck 文件要安全失败
    string bogus = Path.Combine(Path.GetTempPath(), "sts2_t_bogus_" + Guid.NewGuid().ToString("N")[..6] + ".pck");
    File.WriteAllText(bogus, "not a pck at all");
    Check("pck 解析-非法文件不崩", !PckDirectory.Read(bogus).Parsed);
    File.Delete(bogus);

    var all = new ModItem { IsDependency = true, IsArtMod = true, IsContentMod = true };
    ModScanner.BuildTags(all);
    Check("标签-前置库不重复标美化包", all.Tags.Count == 2
          && all.Tags[0].Kind == "lib" && all.Tags[1].Kind == "content");

    var artAndContent = new ModItem { IsArtMod = true, IsContentMod = true };
    ModScanner.BuildTags(artAndContent);
    Check("标签-美化+内容", artAndContent.Tags.Count == 2
          && artAndContent.Tags[0].Kind == "art" && artAndContent.Tags[1].Kind == "content");

    var none = new ModItem { IsContentMod = false };
    ModScanner.BuildTags(none);
    Check("标签-无标签", none.Tags.Count == 0 && !none.HasTags);

    var contentOnly = new ModItem { IsContentMod = true };
    ModScanner.BuildTags(contentOnly);
    Check("标签-仅内容包", contentOnly.Tags.Count == 1 && contentOnly.Tags[0].Text == "内容包");

    // 功能包：有代码，但既不是库/美化包，清单也没声明影响对局
    var util = new ModItem { HasOwnCode = true };
    ModScanner.BuildTags(util);
    Check("标签-功能包", util.Tags.Count == 1 && util.Tags[0].Kind == "util");

    var pureAssets = new ModItem { HasOwnCode = false };
    ModScanner.BuildTags(pureAssets);
    Check("标签-纯资源包不标功能包", pureAssets.Tags.Count == 0);

    var artUtil = new ModItem { HasOwnCode = true, IsArtMod = true };
    ModScanner.BuildTags(artUtil);
    Check("标签-美化包不重复标功能包", artUtil.Tags.Count == 1 && artUtil.Tags[0].Kind == "art");

    // 列表显示名：只留中文，没中文用原名
    Check("显示名-中英混排只留中文",
          ModNameText.Short("弹幕尖塔 DanmakuSpire") == "弹幕尖塔");
    Check("显示名-中文在前英文在后",
          ModNameText.Short("观者 美化版 Watcher Beautified") == "观者 美化版");
    Check("显示名-纯英文保持原名",
          ModNameText.Short("Minty Spire 2") == "Minty Spire 2");
    Check("显示名-纯中文不变",
          ModNameText.Short("崩坏·系列前置") == "崩坏·系列前置");
    Check("显示名-中文夹在英文中间",
          ModNameText.Short("Spire Console｜尖塔控制台 · 遗物") == "尖塔控制台 · 遗物");
    Check("显示名-空名不崩", ModNameText.Short("") == "" && ModNameText.Short(null) == "");

    var mixedName = new ModItem { DisplayName = "弹幕尖塔 DanmakuSpire" };
    Check("显示名-截短后给出原名提示", mixedName.NameText == "弹幕尖塔"
          && mixedName.NameToolTip == "弹幕尖塔 DanmakuSpire");
    var pureEn = new ModItem { DisplayName = "Minty Spire 2" };
    Check("显示名-未截短时不显示提示", pureEn.NameToolTip == null);

    // 自定义名字：改过的名字优先，提示里给出清单原名；清空回到自动识别
    var custom = new ModItem { DisplayName = "弹幕尖塔 DanmakuSpire" };
    var changed = 0;
    custom.PropertyChanged += (_, _) => changed++;
    custom.CustomName = "  弹幕塔  ";
    Check("改名-自定义名优先且去空格", custom.NameText == "弹幕塔" && custom.HasCustomName);
    Check("改名-提示给出原名", custom.NameToolTip == "原名：弹幕尖塔 DanmakuSpire");
    Check("改名-发出属性通知（列表就地刷新）", changed >= 1);
    custom.CustomName = "";
    Check("改名-清空回到自动名", custom.NameText == "弹幕尖塔" && !custom.HasCustomName);
}
// nxm 下载链接解析
var nxCred = NexusDownloadService.Parse("nxm://slaythespire2/mods/103/files/6496?key=abc123&expires=1999999999&user_id=42");
Check("nxm 链接解析", nxCred.Valid && nxCred.GameDomain == "slaythespire2"
      && nxCred.ModId == "103" && nxCred.FileScopedId == "6496"
      && nxCred.Key == "abc123" && nxCred.Expires == 1999999999 && nxCred.UserId == "42");
Check("nxm 空链接无效", !NexusDownloadService.Parse("").Valid);
// 新版 GenerateDownloadUrl 返回签名 CDN 直链
Check("提取 CDN 直链",
      NexusBrowserService.ExtractDownloadUrl("{\"url\":\"https://files.nexus-cdn.com/cf/x.zip?md5=abc&h=def\"}")
        == "https://files.nexus-cdn.com/cf/x.zip?md5=abc&h=def");
Check("提取 nxm 链接兜底",
      NexusBrowserService.ExtractDownloadUrl("something nxm://slaythespire2/mods/344/files/7984?key=k&expires=1 end")
        == "nxm://slaythespire2/mods/344/files/7984?key=k&expires=1");

Console.WriteLine("\n[1.9.0 · 线路自检状态]");
var lh = new LineHealthItem { Source = ModSource.Apricity, Name = "尖塔补给站" };
Check("初始状态是未检测", lh.State == LineHealthState.Unknown && lh.StateText == "未检测");
var seen = new List<string>();
lh.PropertyChanged += (_, e) => seen.Add(e.PropertyName ?? "");
lh.State = LineHealthState.Degraded;
Check("状态文案：能浏览但下载不通 → 下载不通",
      lh.State == LineHealthState.Degraded && lh.StateText == "下载不通");
Check("改状态会发属性通知（状态条就地刷新）",
      seen.Contains("State") && seen.Contains("StateText"), string.Join(",", seen));
Check("其余状态文案齐全",
      new[]
      {
          (LineHealthState.Ok, "正常"),
          (LineHealthState.Down, "不可用"),
          (LineHealthState.NotConfigured, "未配置"),
          (LineHealthState.Checking, "检测中")
      }.All(p => { lh.State = p.Item1; return lh.StateText == p.Item2; }));

Console.WriteLine("\n[1.9.6 · Nexus 登录态判定]");
Check("logged_in 解析为已登录",
      NexusBrowserService.TryParseLoginState("logged_in", out var li) && li);
Check("带引号的 logged_out 解析为未登录",
      NexusBrowserService.TryParseLoginState("\"logged_out\"", out var lo) && !lo);
Check("unknown 不改变状态",
      !NexusBrowserService.TryParseLoginState("unknown", out _) &&
      !NexusBrowserService.TryParseLoginState("", out _) &&
      !NexusBrowserService.TryParseLoginState("true", out _));

Console.WriteLine("\n[1.9.8 · Mod 列表图标]");
var iconRoot = Path.Combine(samples, "mod_icon_probe");
Directory.CreateDirectory(Path.Combine(iconRoot, "with_icon"));
Directory.CreateDirectory(Path.Combine(iconRoot, "no_icon"));
File.WriteAllBytes(Path.Combine(iconRoot, "with_icon", "icon.png"),
    Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
Check("目录里的 icon.png 能被识别",
      ModIconService.FindLocalIcon(Path.Combine(iconRoot, "with_icon"), "") != null);
Check("没有图标文件时返回 null（交给占位符）",
      ModIconService.FindLocalIcon(Path.Combine(iconRoot, "no_icon"), "") == null);
Check("不存在的目录不抛异常",
      ModIconService.FindLocalIcon(Path.Combine(iconRoot, "nope"), "") == null);
Check("目录名里的非法字符会被替换",
      ModIconService.SafeName("a/b:c*?").IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
Check("空目录名有兜底",
      ModIconService.SafeName("") == "mod");
Check("占位符配色稳定（同名同色）",
      ReferenceEquals(ModIconPalette.For("BaseLib"), ModIconPalette.For("BaseLib")));
Check("不同名字能取到不同色（至少两种）",
      new[] { "BaseLib", "RitsuLib", "JmcModLib", "观者" }
        .Select(n => ModIconPalette.For(n)).Distinct().Count() >= 2);

// 下载页头图 → 方形图标：非方图必须居中裁切成方图
var widePng = new System.IO.MemoryStream();
var wbmp = new System.Windows.Media.Imaging.WriteableBitmap(300, 100, 96, 96,
    System.Windows.Media.PixelFormats.Bgra32, null);
wbmp.WritePixels(new System.Windows.Int32Rect(0, 0, 300, 100), new byte[300 * 100 * 4], 300 * 4, 0);
var wenc = new System.Windows.Media.Imaging.PngBitmapEncoder();
wenc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(wbmp));
wenc.Save(widePng);
var squared = ModIconService.ToSquarePng(widePng.ToArray(), 64);
using (var ms2 = new System.IO.MemoryStream(squared ?? Array.Empty<byte>()))
{
    var dec = System.Windows.Media.Imaging.BitmapDecoder.Create(ms2,
        System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
    Check("非方头图被裁成 64×64 方图",
          dec.Frames[0].PixelWidth == 64 && dec.Frames[0].PixelHeight == 64,
          $"{dec.Frames[0].PixelWidth}x{dec.Frames[0].PixelHeight}");
}

Console.WriteLine("\n[1.9.9 · 下载更新后的勾选状态]");
Check("更新已勾选的 Mod：保持勾选（默认不启用也不影响）",
      ImportService.ResolveDownloadedEnableState(true, true, false));
Check("更新未勾选的 Mod：保持未勾选",
      !ImportService.ResolveDownloadedEnableState(true, false, true));
Check("全新安装 + 默认不启用 → 不勾选",
      !ImportService.ResolveDownloadedEnableState(false, false, false));
Check("全新安装 + 默认启用 → 勾选",
      ImportService.ResolveDownloadedEnableState(false, false, true));

Console.WriteLine("\n[1.9.9 · 更新已装 Mod 保留勾选与位置]");
var updV1 = Path.Combine(samples, "_upd_v1");
Directory.CreateDirectory(updV1);
File.WriteAllText(Path.Combine(updV1, "UpdMod.json"),
    "{\"id\":\"updmod\",\"name\":\"UpdMod\",\"version\":\"1.0.0\"}");
ImportService.Import(new[] { updV1 });
var updInstalled = ModScanner.Scan().FirstOrDefault(m => m.ModId == "updmod");
Check("已装 Mod 落在 mods 且处于启用状态",
      updInstalled != null && updInstalled.IsEnabled);

var updV2 = Path.Combine(samples, "_upd_v2");
Directory.CreateDirectory(updV2);
File.WriteAllText(Path.Combine(updV2, "UpdMod.json"),
    "{\"id\":\"updmod\",\"name\":\"UpdMod\",\"version\":\"1.1.0\"}");
ImportService.Import(new[] { updV2 });
var afterUpd = ModScanner.Scan().FirstOrDefault(m => m.ModId == "updmod");
Check("更新后仍是同一个目录且仍启用",
      afterUpd != null && afterUpd.IsEnabled &&
      updInstalled != null && afterUpd.DirName == updInstalled.DirName,
      afterUpd?.DirName ?? "");
Check("更新后版本变成 1.1.0", afterUpd?.Version == "1.1.0", afterUpd?.Version ?? "");

// 未启用的 Mod 更新后不能被挪回 mods
if (afterUpd != null) ModToggle.SetEnabled(afterUpd, false);
ImportService.Import(new[] { updV2 });
var afterDis = ModScanner.Scan().FirstOrDefault(m => m.ModId == "updmod");
Check("未启用的 Mod 更新后仍在 mods_disabled", afterDis != null && !afterDis.IsEnabled);

Console.WriteLine("\n[1.9.11 · 检查更新：版本比对与站点匹配]");
Check("1.2.3 vs 1.2.4 → 后者新",
      UpdateCheckService.CompareVersions("1.2.3", "1.2.4") == -1);
Check("1.10.0 vs 1.9.9 → 前者新（按数字比，不是按字符串）",
      UpdateCheckService.CompareVersions("1.10.0", "1.9.9") == 1);
Check("1.2 与 1.2.0 视为相同",
      UpdateCheckService.CompareVersions("1.2", "1.2.0") == 0);
Check("v1.1.0 前缀 v 可解析",
      UpdateCheckService.CompareVersions("v1.1.0", "1.1.0") == 0);
Check("1.0.0-beta 只取数字段",
      UpdateCheckService.CompareVersions("1.0.0-beta", "1.0.0") == 0);
Check("空版本号返回 null（无法比较）",
      UpdateCheckService.CompareVersions("", "1.0.0") == null);
Check("非数字版本返回 null",
      UpdateCheckService.CompareVersions("最新版", "1.0.0") == null);
Check("两段版本补齐：2.1 小于 2.1.1",
      UpdateCheckService.CompareVersions("2.1", "2.1.1") == -1);

var matchCards = new List<ModCardItem>
{
    new() { Name = "【拔作岛】橘淳之介mod（需 BaseLib）" },
    new() { Name = "BaseLib" },
    new() { Name = "BaseLib Compatibility Helper" }
};
var picked = UpdateCheckService.PickCard(new[] { "BaseLib" }, matchCards);
Check("同名条目优先（BaseLib 而不是「需 BaseLib」那条）",
      picked != null && picked.Name == "BaseLib", picked?.Name ?? "null");
Check("卡片名包含本地名也能匹配",
      UpdateCheckService.MatchScore("【拔作岛】橘淳之介mod（需 BaseLib）", new[] { "橘淳之介mod" }) > 0);
Check("完全不沾的名字不匹配",
      UpdateCheckService.MatchScore("KaguyaSilentRavenSkin", new[] { "BaseLib" }) == 0);
Check("太短的名字不参与匹配（避免误配）",
      UpdateCheckService.MatchScore("Lib", new[] { "BaseLib" }) == 0);

// 手动跑真实站点的联调用例：设 LIVE_UPDATE_CHECK=1 才执行（默认不联网，保持测试确定性）。
if (Environment.GetEnvironmentVariable("LIVE_UPDATE_CHECK") == "1")
{
    Console.WriteLine("\n[LIVE · 检查更新（真实站点）]");
    foreach (var probe in new[]
    {
        new ModItem { DirName = "BaseLib", DisplayName = "BaseLib", ModId = "BaseLib",
                      Version = "3.4.0", InstalledAt = DateTime.Now.AddDays(-30) },
        new ModItem { DirName = "RitsuLib", DisplayName = "RitsuLib", ModId = "RitsuLib",
                      Version = "0.9.9", InstalledAt = DateTime.Now.AddDays(-30) },
        new ModItem { DirName = "NoSuchMod", DisplayName = "ThisModDoesNotExist12345",
                      ModId = "nosuchmod", Version = "1.0.0", InstalledAt = DateTime.Now.AddDays(-30) }
    })
    {
        var live = await UpdateCheckService.CheckAsync(probe, "", "");
        Console.WriteLine($"  {probe.DisplayName}: ok={live.Ok} found={live.Found} site={live.SiteName} " +
                          $"hasUpdate={live.HasUpdate} undetermined={live.Undetermined} " +
                          $"local={live.LocalVersionText} remote={live.RemoteVersionText}");
        Console.WriteLine($"      note={live.SiteNote}");
        if (live.Message.Length > 0) Console.WriteLine($"      msg={live.Message}");
        if (live.Card != null) Console.WriteLine($"      card={live.Card.Name} id={live.Card.Id}");
    }
}

Console.WriteLine("\n[1.9.14 · Mod 头图：裁切落盘 + 落地回填]");
var coverPath = ModIconService.SaveCover("CoverTest", MakePng(300, 200));
Check("头图裁成方图并写进缓存目录", coverPath != null && File.Exists(coverPath),
      coverPath ?? "null");
if (coverPath != null)
{
    using var cfs = File.OpenRead(coverPath);
    var cdec = System.Windows.Media.Imaging.BitmapDecoder.Create(
        cfs, System.Windows.Media.Imaging.BitmapCreateOptions.None,
        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
    var cf = cdec.Frames[0];
    Check("缓存图是 128×128 的正方形", cf.PixelWidth == 128 && cf.PixelHeight == 128,
          $"{cf.PixelWidth}×{cf.PixelHeight}");
}

var iconItem = new ModItem { DirName = "IconNotify" };
var iconChanged = new List<string>();
iconItem.PropertyChanged += (_, ev) => iconChanged.Add(ev.PropertyName ?? "");
if (coverPath != null) iconItem.IconImage = ModIconService.LoadFrom(coverPath);
Check("回填图标会发 PropertyChanged（列表立刻换图，不用等下次刷新）",
      iconChanged.Contains("IconImage") && iconChanged.Contains("HasIcon") && iconItem.HasIcon,
      string.Join(",", iconChanged));
Check("同一个图重复赋值不再发通知（避免无谓重绘）",
      RunAgain() == false);

bool RunAgain()
{
    int n = 0;
    iconItem.PropertyChanged += (_, _) => n++;
    iconItem.IconImage = iconItem.IconImage;
    return n > 0;
}

Console.WriteLine("\n[1.9.15 · 下载页卡片自适应]");
{
    // 关键：不管窗口多宽，一行都要刚好填满，不能剩一大块空白
    bool allFilled = true;
    string worst = "";
    for (int w = 360; w <= 1400; w += 10)
    {
        var (cols, itemW) = CardWrapPanel.Measure(w, 24, 150, 210, 12);
        double used = cols * itemW + (cols - 1) * 12;
        bool clamped = cols >= 24 && itemW >= 210 - 0.01;   // 张数不够、按上限封顶的合法情况
        if (!clamped && Math.Abs(used - w) > 0.51)
        {
            allFilled = false;
            worst = $"w={w} cols={cols} item={itemW:F1} used={used:F1}";
            break;
        }
    }
    Check("任意宽度下卡片行都刚好填满（不再留大片空白）", allFilled, worst);

    var (c1000, w1000) = CardWrapPanel.Measure(1000, 24, 150, 210, 12);
    Check("1000 宽放 6 列", c1000 == 6, $"cols={c1000} item={w1000:F1}");
    var (c960, w960) = CardWrapPanel.Measure(960, 24, 150, 210, 12);
    Check("960 宽仍放 6 列（卡片收到下限 150 再换列）",
          c960 == 6 && Math.Abs(w960 - 150) < 0.01, $"cols={c960} item={w960:F1}");
    var (c940, w940) = CardWrapPanel.Measure(940, 24, 150, 210, 12);
    Check("940 宽变 5 列，卡片撑到 178.4（而不是掉列留白）",
          c940 == 5 && Math.Abs(w940 - 178.4) < 0.01, $"cols={c940} item={w940:F1}");
    var (c2, w2) = CardWrapPanel.Measure(1000, 2, 150, 210, 12);
    Check("只有 2 张卡片时按上限封顶，不被拉成巨幅",
          c2 == 2 && Math.Abs(w2 - 210) < 0.01, $"cols={c2} item={w2:F1}");
    var (c0, _) = CardWrapPanel.Measure(1000, 0, 150, 210, 12);
    Check("没有卡片时不出列", c0 == 0);
}

Console.WriteLine("\n[1.9.18 · 全新安装必须带上 Steam 模拟器文件]");
{
    // 用户实测：干净目录导入本体包后，游戏报 "Unable to load DLL 'steam_api64'"。
    // 原因是模拟器文件被无条件跳过，空目录里就永远没有这个 dll。
    Check("空目录导入时，包里的 steam_api64.dll 必须写进去",
          !GamePackageService.ShouldKeepExisting("data_sts2_windows_x86_64/steam_api64.dll", false));
    Check("本地已有 steam_api64.dll 时保留，不用包内覆盖",
          GamePackageService.ShouldKeepExisting("data_sts2_windows_x86_64/steam_api64.dll", true));
    Check("steam_api64.rne / .xdg 同样按「有则保留、无则写入」",
          !GamePackageService.ShouldKeepExisting("data_sts2_windows_x86_64/steam_api64.rne", false)
          && GamePackageService.ShouldKeepExisting("data_sts2_windows_x86_64/steam_api64.xdg", true));
    Check("Mod 目录、启动器文件永远不从本体包写入",
          GamePackageService.ShouldKeepExisting("mods/anything.json", false)
          && GamePackageService.ShouldKeepExisting("launcher_config.json", false));
    Check("普通游戏文件照常覆盖（不受保留规则影响）",
          !GamePackageService.ShouldKeepExisting("SlayTheSpire2.exe", true)
          && !GamePackageService.ShouldKeepExisting("data_sts2_windows_x86_64/GodotSharp.dll", true));
}

Console.WriteLine("\n[1.9.20 · 顺序下载：任务状态]");
{
    var t = new DownloadTask { Name = "排队测试" };
    Check("新建任务默认在下载态（显示进度条、不能取消）",
          t.ShowProgress && !t.CanCancel && !t.Queued && !t.Done);

    var changed = new List<string>();
    t.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? "");
    t.Queued = true;
    Check("进入排队后隐藏进度条、显示取消排队",
          !t.ShowProgress && t.CanCancel);
    Check("排队状态变化会通知 UI（Queued/ShowProgress/CanCancel）",
          changed.Contains("Queued") && changed.Contains("ShowProgress") && changed.Contains("CanCancel"),
          string.Join(",", changed));

    changed.Clear();
    t.QueuePosition = 3;
    Check("排队序号变化会通知", changed.Contains("QueuePosition"));

    t.Queued = false;
    t.Done = true;
    Check("下载结束后不再显示进度条、也不能取消", !t.ShowProgress && !t.CanCancel);
}

Console.WriteLine("\n[1.9.21 · 下载的 Mod 不要哈希目录名]");
{
    Check("GUID/哈希算「无意义名字」",
          PathSafety.LooksLikeNoiseName("34a5cd68af4643eebef4a8ee09e2a107")
          && PathSafety.LooksLikeNoiseName("3e83212610d0481c94ddb997efeda11b")
          && PathSafety.LooksLikeNoiseName("1234567890123"));
    Check("正常名字不算乱码",
          !PathSafety.LooksLikeNoiseName("BaseLib.v3.4.8")
          && !PathSafety.LooksLikeNoiseName("快速SL（支持多人_手柄_可配置快捷键）")
          && !PathSafety.LooksLikeNoiseName("anaer regentSkin储君_d2e77d"));

    // 压缩包名是 GUID 时，导入后的目录名要用清单里的 name
    var noiseZip = Path.Combine(samples, "34a5cd68af4643eebef4a8ee09e2a107.zip");
    var zsrc = Path.Combine(samples, "_noisesrc");
    if (Directory.Exists(zsrc)) Directory.Delete(zsrc, true);
    Directory.CreateDirectory(zsrc);
    File.WriteAllText(Path.Combine(zsrc, "demo_manifest.json"),
        "{\"id\":\"demoNoise\",\"name\":\"示例Mod名\",\"version\":\"1.0.0\"}", new UTF8Encoding(false));
    File.WriteAllBytes(Path.Combine(zsrc, "demo.pck"), new byte[] { 1, 2, 3 });
    if (File.Exists(noiseZip)) File.Delete(noiseZip);
    ZipFile.CreateFromDirectory(zsrc, noiseZip);

    var imp = ImportService.Import(new[] { noiseZip });
    var okName = imp.Where(r => r.Ok).Select(r => r.Name).FirstOrDefault() ?? "";
    Check("GUID 命名的包导入后用清单名当目录名", okName == "示例Mod名", okName);
    Check("哈希目录名没有落进 mods",
          !Directory.Exists(Path.Combine(Paths.ModsDir, "34a5cd68af4643eebef4a8ee09e2a107")));

    // 已有的哈希目录：启动时的修正器要把它改成清单名
    var legacy = Path.Combine(Paths.ModsDir, "aabbccddeeff00112233445566778899");
    if (Directory.Exists(legacy)) Directory.Delete(legacy, true);
    Directory.CreateDirectory(legacy);
    File.WriteAllText(Path.Combine(legacy, "legacy_manifest.json"),
        "{\"id\":\"legacyOne\",\"name\":\"老目录改名测试\",\"version\":\"1.0.0\"}", new UTF8Encoding(false));
    var fixedUp = ModNameFixer.FixNoiseNames();
    Check("启动时把哈希目录名改成清单名",
          Directory.Exists(Path.Combine(Paths.ModsDir, "老目录改名测试")) && !Directory.Exists(legacy),
          string.Join(";", fixedUp.Select(x => x.From + "->" + x.To)));
    Check("正常名字的目录不会被改名",
          Directory.Exists(Path.Combine(Paths.ModsDir, "示例Mod名")));
}

Console.WriteLine("\n[1.9.22 · 崩溃分析覆盖更多报错原因]");
{
    GameCrashAnalysis? CrashFromText(string name, string text, int? exitCode = 1, bool modded = true,
        List<string>? dups = null)
    {
        var dir = Path.Combine(samples, "crash_" + name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var log = Path.Combine(dir, "godot.log");
        File.WriteAllText(log, text, Encoding.UTF8);
        return GameCrashAnalyzer.Analyze(new GameCrashContext
        {
            Crashed = true, ExitCode = exitCode, Modded = modded,
            GodotLogPath = log, DuplicateMods = dups ?? new List<string>()
        });
    }

    // 证据提取：正常日志里的 "0 failed" / Steamworks INFO 不能当成错误
    Check("正常 INFO 行（0 failed）不算错误证据",
          !GameCrashAnalyzer.IsErrorLine("[INFO] [BaseLib] Applied 287 patches successfully, 0 failed"));
    Check("Steamworks 尝试初始化行不算错误证据",
          !GameCrashAnalyzer.IsErrorLine("[INFO] Steamworks: attempting initialization..."));
    Check("Fatal error / 栈帧算错误证据",
          GameCrashAnalyzer.IsErrorLine("Fatal error. 0xC0000005")
          && GameCrashAnalyzer.IsErrorLine("at Steamworks.NativeMethods.SteamInternal_SteamAPI_Init(IntPtr, IntPtr)"));

    var aSteamDll = CrashFromText("steam_dll",
        "[INFO] Steamworks: attempting initialization...\n"
        + "[ERROR] Unable to load DLL 'steam_api64' or one of its dependencies: 找不到指定的模块。 (0x8007007E)\n");
    Check("steam_api64 缺失 → 归类为 Steam 组件缺失",
          aSteamDll != null && aSteamDll.Cause.Contains("steam_api64"), aSteamDll?.Cause ?? "");

    var aSteamInit = CrashFromText("steam_init",
        "Fatal error. 0xC0000005\n"
        + "   at Steamworks.NativeMethods.SteamInternal_SteamAPI_Init(IntPtr, IntPtr)\n"
        + "   at Steamworks.SteamAPI.InitEx(System.String ByRef)\n"
        + "[20:20:03]Process Exit: PID 4104, Exit Code 0xc0000005\n");
    Check("SteamInternal_SteamAPI_Init 崩溃 → 归类为 Steam 初始化崩溃（联机补丁）",
          aSteamInit != null && aSteamInit.Cause.Contains("Steam 初始化崩溃"), aSteamInit?.Cause ?? "");

    var aStack = CrashFromText("stack",
        "[ERROR] System.StackOverflowException: The requested operation caused a stack overflow.\n");
    Check("StackOverflowException → 归类为栈溢出",
          aStack != null && aStack.Cause.Contains("栈溢出"), aStack?.Cause ?? "");

    var aCoreclr = CrashFromText("coreclr",
        "Fatal error. 0xC0000005\n   at MegaCrit.Sts2.Core.Nodes.NGame.InitializePlatform()\n");
    Check("非 Steam 的 coreclr 访问冲突 → 归类为 .NET 运行时崩溃",
          aCoreclr != null && aCoreclr.Cause.Contains(".NET 运行时"), aCoreclr?.Cause ?? "");

    var aOom = CrashFromText("oom",
        "[ERROR] System.OutOfMemoryException: Exception of type 'System.OutOfMemoryException' was thrown.\n");
    Check("OutOfMemoryException → 归类为内存不足",
          aOom != null && aOom.Cause.Contains("内存不足"), aOom?.Cause ?? "");

    var aDll = CrashFromText("dll",
        "[ERROR] System.DllNotFoundException: Unable to load DLL 'zlib1.dll': 找不到指定的模块。\n");
    Check("普通 DllNotFoundException → 归类为缺少运行库 DLL",
          aDll != null && aDll.Cause.Contains("DLL") && !aDll.Cause.Contains("Steam"), aDll?.Cause ?? "");

    var aBadImage = CrashFromText("badimage",
        "[ERROR] System.BadImageFormatException: Could not load file or assembly 'Foo.dll'.\n");
    Check("BadImageFormatException → 归类为 DLL 位数不匹配",
          aBadImage != null && aBadImage.Cause.Contains("位数不匹配"), aBadImage?.Cause ?? "");

    var aJson = CrashFromText("json",
        "[ERROR] Newtonsoft.Json.JsonReaderException: Unexpected character encountered while parsing value: }. "
        + "Path 'name', line 1. (mod manifest)\n");
    Check("清单 JSON 解析失败 → 归类为清单损坏",
          aJson != null && aJson.Cause.Contains("清单") && aJson.Cause.Contains("损坏"), aJson?.Cause ?? "");

    var aSave = CrashFromText("save",
        "[ERROR] System.IO.InvalidDataException: save file is corrupt\n");
    Check("InvalidDataException + save → 归类为存档损坏",
          aSave != null && aSave.Cause.Contains("存档"), aSave?.Cause ?? "");

    var aDep = CrashFromText("dep",
        "[ERROR] Mod FooMod requires mod baselib but it is not installed\n");
    Check("缺前置 → 归类为依赖不满足",
          aDep != null && aDep.Cause.Contains("依赖"), aDep?.Cause ?? "");

    var aPerm = CrashFromText("perm",
        "[ERROR] System.UnauthorizedAccessException: Access to the path 'D:\\GAME\\StS2\\mods\\x.json' is denied.\n");
    Check("拒绝访问 → 归类为权限 / 磁盘",
          aPerm != null && aPerm.Cause.Contains("权限"), aPerm?.Cause ?? "");

    var aGpu = CrashFromText("gpu",
        "[ERROR] DXGI_ERROR_DEVICE_REMOVED: device lost\n");
    Check("DXGI 设备丢失 → 归类为渲染驱动 / 显卡",
          aGpu != null && aGpu.Cause.Contains("渲染"), aGpu?.Cause ?? "");

    var aConflict = CrashFromText("conflict",
        "[ERROR] Duplicate mod id 'baselib' detected, skipping\n");
    Check("重复 mod id → 归类为 Mod 冲突",
          aConflict != null && aConflict.Cause.Contains("冲突"), aConflict?.Cause ?? "");

    var aDup = CrashFromText("dups", "nothing useful here\n",
        dups: new List<string> { "baselib（BaseLib / BaseLib_2）" });
    Check("上下文里有重复 Mod → 归类为 Mod 冲突并点名",
          aDup != null && aDup.Cause.Contains("冲突") && aDup.Cause.Contains("baselib"), aDup?.Cause ?? "");

    var aExit = CrashFromText("exitcode", "normal startup line\n", exitCode: unchecked((int)0xC0000409));
    Check("无证据时按退出码 0xC0000409 归类",
          aExit != null && aExit.Cause.Contains("0xC0000409"), aExit?.Cause ?? "");
    var aExit5 = CrashFromText("exitcode5", "normal startup line\n", exitCode: unchecked((int)0xC0000005));
    Check("无证据时按退出码 0xC0000005 归类",
          aExit5 != null && aExit5.Cause.Contains("0xC0000005"), aExit5?.Cause ?? "");

    // 反向：普通日志（全是 INFO / 0 failed）不能命中任何具体原因，应落到通用兜底
    var aBenign = CrashFromText("benign",
        "[INFO] [BaseLib] Applied 287 patches successfully, 0 failed\n"
        + "[INFO] Steamworks: attempting initialization...\n"
        + "[INFO] Steamworks initialization succeeded!\n");
    Check("正常日志不会误判成具体故障（走通用兜底）",
          aBenign != null && aBenign.Cause.Contains("未能提取到具体异常"), aBenign?.Cause ?? "");

    // 反向：Mod 报错里带 Steam 字样，也不能误判成 Steam 初始化崩溃
    var aSteamName = CrashFromText("steam_name",
        "[ERROR] [SteamWorkshopHelper] NullReferenceException: Object reference not set to an instance of an object\n");
    Check("普通 Mod 名带 Steam 不会误判为 Steam 初始化崩溃",
          aSteamName != null && !aSteamName.Cause.Contains("Steam 初始化崩溃"), aSteamName?.Cause ?? "");
}

Console.WriteLine("\n[1.9.24 · 未安装本体时拒绝启用联机补丁]");
{
    var patchSrc = Path.GetFullPath(Path.Combine(root, "..", "..", "..", "..", "onlinepatch"));
    Func<string, Stream?> OpenReal = name =>
    {
        var rel = name.StartsWith("onlinepatch/") ? name["onlinepatch/".Length..] : name;
        var p = Path.Combine(patchSrc, rel.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(p) ? File.OpenRead(p) : null;
    };

    // 干净安装目录（没有 SlayTheSpire2.exe）：启用必须被拒绝，且不写任何文件、不建备份目录
    var emptyRoot = Path.Combine(samples, "onlinepatch_nogame");
    if (Directory.Exists(emptyRoot)) Directory.Delete(emptyRoot, true);
    Directory.CreateDirectory(emptyRoot);
    var stNo = OnlinePatchService.GetStatus(emptyRoot);
    Check("无本体目录：状态为未启用且标记 NoGame",
          stNo.State == OnlinePatchState.Disabled && stNo.NoGame, stNo.Text);
    var enNo = OnlinePatchService.Enable(emptyRoot, OpenReal);
    Check("无本体目录：一键启用被拒绝",
          !enNo.Ok && enNo.Message.Contains("未检测到游戏本体"), enNo.Message);
    Check("无本体目录：拒绝后不写任何补丁文件、不建 data 目录",
          OnlinePatchService.Files.All(f => !File.Exists(Path.Combine(emptyRoot, f.RelativePath)))
          && !Directory.Exists(Path.Combine(emptyRoot, "data_sts2_windows_x86_64")));
    var disNo = OnlinePatchService.Disable(emptyRoot);
    Check("无本体目录：关闭不报错也不建备份",
          disNo.Ok && disNo.BackupDir == null);

    var gameRoot = Path.Combine(samples, "onlinepatch_root");
    if (Directory.Exists(gameRoot)) Directory.Delete(gameRoot, true);
    Directory.CreateDirectory(gameRoot);
    File.WriteAllBytes(Path.Combine(gameRoot, "SlayTheSpire2.exe"), new byte[] { 0x4D, 0x5A });

    var st0 = OnlinePatchService.GetStatus(gameRoot);
    Check("全新游戏目录：联机补丁状态为未启用", st0.State == OnlinePatchState.Disabled && !st0.NoGame, st0.Text);

    // 模拟老补丁残留（direct64.dll + 旧 winmm.dll）
    File.WriteAllBytes(Path.Combine(gameRoot, "direct64.dll"), new byte[] { 1, 2, 3 });
    File.WriteAllBytes(Path.Combine(gameRoot, "winmm.dll"), new byte[] { 9, 9 });
    var stOld = OnlinePatchService.GetStatus(gameRoot);
    Check("只有旧补丁文件时判为「旧版 / 其它来源」", stOld.State == OnlinePatchState.Outdated, stOld.Text);

    var en = OnlinePatchService.Enable(gameRoot, OpenReal);
    Check("一键启用成功并写入 6 个文件",
          en.Ok && OnlinePatchService.Files.All(f => File.Exists(Path.Combine(gameRoot, f.RelativePath))), en.Message);
    Check("启用后状态为已启用（内置新版）", OnlinePatchService.GetStatus(gameRoot).State == OnlinePatchState.Enabled);
    Check("启用前把原有文件备份走了", en.BackupDir != null && File.Exists(Path.Combine(en.BackupDir, "direct64.dll")));

    var dis = OnlinePatchService.Disable(gameRoot);
    Check("一键关闭成功并移除补丁文件",
          dis.Ok && !File.Exists(Path.Combine(gameRoot, "winmm.dll"))
          && !File.Exists(Path.Combine(gameRoot, "Sts2NetFix.dll"))
          && !File.Exists(Path.Combine(gameRoot, "SteamFix64.dll"))
          && !File.Exists(Path.Combine(gameRoot, "winmm.txt"))
          && !File.Exists(Path.Combine(gameRoot, "SteamFix.ini"))
          && !File.Exists(Path.Combine(gameRoot, "direct64.dll")), dis.Message);
    Check("关闭后回到未启用状态", OnlinePatchService.GetStatus(gameRoot).State == OnlinePatchState.Disabled);
    Check("关闭不会删掉原版 steam_api64.dll",
          File.Exists(Path.Combine(gameRoot, "data_sts2_windows_x86_64", "steam_api64.dll")));
    Check("关闭前也做了备份", dis.BackupDir != null && File.Exists(Path.Combine(dis.BackupDir, "Sts2NetFix.dll")));

    // 缺资源时：整个不写，不留半套（目录里有本体，否则会先被「未安装本体」拦下）
    var root2 = Path.Combine(samples, "onlinepatch_root2");
    if (Directory.Exists(root2)) Directory.Delete(root2, true);
    Directory.CreateDirectory(root2);
    File.WriteAllBytes(Path.Combine(root2, "SlayTheSpire2.exe"), new byte[] { 0x4D, 0x5A });
    var bad = OnlinePatchService.Enable(root2, name => name.EndsWith("Sts2NetFix.dll") ? null : OpenReal(name));
    Check("内置资源缺失时启用失败且不写任何文件",
          !bad.Ok && !File.Exists(Path.Combine(root2, "winmm.dll")), bad.Message);

    // 关闭时没有补丁也不报错
    var disNone = OnlinePatchService.Disable(root2);
    Check("本来就没启用时关闭直接返回成功", disNone.Ok, disNone.Message);
}

Console.WriteLine("\n[1.9.25 · 游戏本体页删除当前本体包]");
{
    var empty = Path.Combine(samples, "uninstall_empty");
    if (Directory.Exists(empty)) Directory.Delete(empty, true);
    Directory.CreateDirectory(empty);
    var r0 = GamePackageService.UninstallGame(empty);
    Check("未安装本体时删除返回失败且提示原因",
          !r0.Ok && r0.Message.Contains("没有安装游戏本体"), r0.Message);

    var dir = Path.Combine(samples, "uninstall_game");
    if (Directory.Exists(dir)) Directory.Delete(dir, true);
    Directory.CreateDirectory(dir);
    Directory.CreateDirectory(Path.Combine(dir, "data_sts2_windows_x86_64"));
    File.WriteAllBytes(Path.Combine(dir, "SlayTheSpire2.exe"), new byte[] { 1 });
    File.WriteAllBytes(Path.Combine(dir, "SlayTheSpire2.pck"), new byte[] { 2 });
    File.WriteAllBytes(Path.Combine(dir, "release_info.json"), "{}"u8.ToArray());
    File.WriteAllBytes(Path.Combine(dir, "data_sts2_windows_x86_64", "steam_api64.dll"), new byte[] { 3 });
    File.WriteAllBytes(Path.Combine(dir, "data_sts2_windows_x86_64", "game.pck"), new byte[] { 4 });
    File.WriteAllBytes(Path.Combine(dir, "fmod.dll"), new byte[] { 5 });
    File.WriteAllBytes(Path.Combine(dir, "winmm.dll"), new byte[] { 6 });
    File.WriteAllBytes(Path.Combine(dir, "Sts2NetFix.dll"), new byte[] { 7 });
    Directory.CreateDirectory(Path.Combine(dir, "mods", "SomeMod"));
    File.WriteAllBytes(Path.Combine(dir, "mods", "SomeMod", "steam_api64.dll"), new byte[] { 8 });
    File.WriteAllBytes(Path.Combine(dir, "Sts2Launcher.exe"), new byte[] { 9 });
    File.WriteAllBytes(Path.Combine(dir, "launcher_config.json"), "{}"u8.ToArray());
    File.WriteAllBytes(Path.Combine(dir, "launcher.log"), "log"u8.ToArray());
    File.WriteAllBytes(Path.Combine(dir, "启动器使用说明.txt"), "doc"u8.ToArray());
    File.WriteAllBytes(Path.Combine(dir, "首次使用.txt"), "doc"u8.ToArray());
    Directory.CreateDirectory(Path.Combine(dir, "launcher_tools"));
    File.WriteAllBytes(Path.Combine(dir, "launcher_tools", "7z.exe"), new byte[] { 10 });
    var bakDir = Path.Combine(samples, "sts2_launcher_backup", "v0.1.0");
    Directory.CreateDirectory(bakDir);
    File.WriteAllBytes(Path.Combine(bakDir, "SlayTheSpire2.exe"), new byte[] { 11 });

    var r1 = GamePackageService.UninstallGame(dir);
    Check("删除本体成功", r1.Ok, r1.Message);
    Check("本体文件与引擎数据目录已删除",
          !File.Exists(Path.Combine(dir, "SlayTheSpire2.exe"))
          && !File.Exists(Path.Combine(dir, "SlayTheSpire2.pck"))
          && !File.Exists(Path.Combine(dir, "release_info.json"))
          && !Directory.Exists(Path.Combine(dir, "data_sts2_windows_x86_64"))
          && !File.Exists(Path.Combine(dir, "fmod.dll")));
    Check("联机补丁文件一并删除",
          !File.Exists(Path.Combine(dir, "winmm.dll")) && !File.Exists(Path.Combine(dir, "Sts2NetFix.dll")));
    Check("保留 Mod（含 Mod 内同名 dll）、启动器、配置、日志与说明文档",
          File.Exists(Path.Combine(dir, "mods", "SomeMod", "steam_api64.dll"))
          && File.Exists(Path.Combine(dir, "Sts2Launcher.exe"))
          && File.Exists(Path.Combine(dir, "launcher_config.json"))
          && File.Exists(Path.Combine(dir, "launcher.log"))
          && File.Exists(Path.Combine(dir, "启动器使用说明.txt"))
          && File.Exists(Path.Combine(dir, "首次使用.txt"))
          && File.Exists(Path.Combine(dir, "launcher_tools", "7z.exe")));
    Check("历史备份不受影响", File.Exists(Path.Combine(bakDir, "SlayTheSpire2.exe")));

    var r2 = GamePackageService.UninstallGame(dir);
    Check("再次删除提示没有安装本体", !r2.Ok && r2.Message.Contains("没有安装游戏本体"), r2.Message);
}

Console.WriteLine("\n[1.9.26 · 删除选中的历史备份本体]");
{
    var broot = Path.Combine(samples, "backup_root_test");
    if (Directory.Exists(broot)) Directory.Delete(broot, true);
    var b1 = Path.Combine(broot, "v0.1.0");
    var b2 = Path.Combine(broot, "v0.2.0");
    Directory.CreateDirectory(b1);
    Directory.CreateDirectory(b2);
    File.WriteAllBytes(Path.Combine(b1, "SlayTheSpire2.exe"), new byte[] { 1 });
    File.WriteAllBytes(Path.Combine(b1, "release_info.json"), "{\"version\":\"v0.1.0\"}"u8.ToArray());
    File.WriteAllBytes(Path.Combine(b2, "SlayTheSpire2.exe"), new byte[] { 2 });
    var outside = Path.Combine(samples, "backup_outside");
    if (Directory.Exists(outside)) Directory.Delete(outside, true);
    Directory.CreateDirectory(outside);
    File.WriteAllBytes(Path.Combine(outside, "keep.txt"), new byte[] { 3 });

    var d1 = GamePackageService.DeleteBackup(b1, broot);
    Check("删除选中的历史备份成功", d1.Ok && !Directory.Exists(b1), d1.Message);
    Check("其它历史备份不受影响", Directory.Exists(b2) && File.Exists(Path.Combine(b2, "SlayTheSpire2.exe")));
    var d2 = GamePackageService.DeleteBackup(outside, broot);
    Check("拒绝删除备份根目录之外的目录", !d2.Ok && File.Exists(Path.Combine(outside, "keep.txt")), d2.Message);
    var d3 = GamePackageService.DeleteBackup(broot, broot);
    Check("拒绝删除备份根目录本身", !d3.Ok && Directory.Exists(broot), d3.Message);
    var d4 = GamePackageService.DeleteBackup(Path.Combine(broot, "nope"), broot);
    Check("备份不存在时返回失败", !d4.Ok, d4.Message);
}

Console.WriteLine("\n[1.9.27 · 游戏运行中的 Mod 管理（待生效队列）]");
{
    PendingModService.Clear();
    var pa = Path.Combine(Paths.ModsDir, "PendingA");
    var pb = Path.Combine(Paths.DisabledDir, "PendingB");
    var pc = Path.Combine(Paths.ModsDir, "PendingC");
    foreach (var d in new[] { pa, pb, pc, Path.Combine(Paths.DisabledDir, "PendingA"), Path.Combine(Paths.ModsDir, "PendingB"),
                              Path.Combine(Paths.DisabledDir, "pending_import"), Path.Combine(Paths.ModsDir, "pending_import") })
        if (Directory.Exists(d)) Directory.Delete(d, true);
    Directory.CreateDirectory(pa);
    Directory.CreateDirectory(pb);
    Directory.CreateDirectory(pc);
    File.WriteAllText(Path.Combine(pa, "pendinga.json"), "{\"id\":\"pendinga\",\"name\":\"待生效A\",\"version\":\"1.0\"}", Encoding.UTF8);
    File.WriteAllText(Path.Combine(pb, "pendingb.json"), "{\"id\":\"pendingb\",\"name\":\"待生效B\",\"version\":\"1.0\"}", Encoding.UTF8);
    File.WriteAllText(Path.Combine(pc, "pendingc.json"), "{\"id\":\"pendingc\",\"name\":\"待生效C\"}", Encoding.UTF8);

    PendingModService.EnqueueEnable("PendingA", false, "待生效A");
    PendingModService.EnqueueEnable("PendingB", true, "待生效B");
    PendingModService.EnqueueEnable("PendingA", false, "待生效A");
    var q1 = PendingModService.Load();
    Check("入队后磁盘未改动（A 仍在 mods，B 仍在 mods_disabled）",
          q1.Count == 2 && Directory.Exists(pa) && Directory.Exists(pb));
    Check("同一 Mod 重复切换合并为一条", q1.Count(o => o.DirName == "PendingA") == 1);

    PendingModService.EnqueueEnable("PendingC", false, "待生效C");
    PendingModService.EnqueueDelete("PendingC", "待生效C");
    var q2 = PendingModService.Load();
    Check("删除会覆盖同一 Mod 的启用/禁用记录",
          q2.Count(o => o.DirName == "PendingC") == 1
          && q2.Any(o => o.DirName == "PendingC" && o.Kind == PendingModService.KindDelete));

    var impSrc = Path.Combine(samples, "_pending_imp_src");
    if (Directory.Exists(impSrc)) Directory.Delete(impSrc, true);
    Directory.CreateDirectory(impSrc);
    File.WriteAllText(Path.Combine(impSrc, "pendingimp.json"), "{\"id\":\"pendingimp\",\"name\":\"待安装Mod\",\"version\":\"1.0\"}", Encoding.UTF8);
    File.WriteAllBytes(Path.Combine(impSrc, "pendingimp.pck"), new byte[] { 7, 7 });
    var impZip = Path.Combine(samples, "pending_import.zip");
    if (File.Exists(impZip)) File.Delete(impZip);
    ZipFile.CreateFromDirectory(impSrc, impZip);
    var staged = PendingModService.StageImport(impZip);
    Check("导入暂存成功（源文件复制进暂存目录）", File.Exists(staged));
    PendingModService.EnqueueImport(staged, "待安装Mod", enable: false);
    Check("待生效队列共 4 条", PendingModService.Load().Count == 4);

    var res = PendingModService.Apply();
    Check("应用成功 4 项", res.Ok && res.Applied == 4, res.Message);
    Check("禁用 A：目录移到 mods_disabled",
          !Directory.Exists(pa) && Directory.Exists(Path.Combine(Paths.DisabledDir, "PendingA")));
    Check("启用 B：目录移到 mods",
          Directory.Exists(Path.Combine(Paths.ModsDir, "PendingB")) && !Directory.Exists(pb));
    Check("删除 C：目录已删掉",
          !Directory.Exists(pc) && !Directory.Exists(Path.Combine(Paths.DisabledDir, "PendingC")));
    Check("导入：装好且按记录未启用（在 mods_disabled）",
          Directory.Exists(Path.Combine(Paths.DisabledDir, "pending_import"))
          && File.Exists(Path.Combine(Paths.DisabledDir, "pending_import", "pendingimp.json")));
    Check("应用后队列清空、暂存清理", !PendingModService.HasPending && !File.Exists(staged));

    var gone = PendingModService.StageImport(impZip);
    PendingModService.EnqueueImport(gone, "丢失的Mod", enable: true);
    File.Delete(gone);
    var badRes = PendingModService.Apply();
    Check("待安装源丢失：应用失败并保留在队列里",
          !badRes.Ok && PendingModService.HasPending && badRes.Failed.Count == 1, badRes.Message);
    PendingModService.Clear();
    Check("撤销全部待生效改动后队列清空", !PendingModService.HasPending);
}

Console.WriteLine("\n[1.9.28 · Harmony 补丁失败点名具体 Mod（不再误判前置库）]");
{
    GameCrashAnalysis? CrashFromLog(string name, string text, List<string>? prereqs = null,
        int? exitCode = unchecked((int)0xC0000005))
    {
        var dir = Path.Combine(samples, "crash_" + name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var log = Path.Combine(dir, "godot.log");
        File.WriteAllText(log, text, Encoding.UTF8);
        return GameCrashAnalyzer.Analyze(new GameCrashContext
        {
            Crashed = true, ExitCode = exitCode, Modded = true,
            GodotLogPath = log, PrerequisiteMods = prereqs ?? new List<string>()
        });
    }

    var harmonyLog =
        "[INFO] [DanmakuSpire] [Harmony] 补丁安装失败，其他补丁继续：DanmakuSpire.DanmakuSpireCode.GameIntegration.Rules.CharacterFactPatches+CharacterPreselectedPatch | 受影响规则  | HarmonyLib.HarmonyException: Patching exception in method virtual System.Void MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectScreen::SelectCharacter(MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectButton charSelectButton)\n"
        + "---> System.Exception: Parameter \"characterModel\" not found in method virtual System.Void MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectScreen::SelectCharacter(MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectButton charSelectButton)\n"
        + "at HarmonyLib.MethodCreatorTools.EmitCallParameter(MethodCreator creator, MethodInfo patch, Boolean allowFirsParamPassthrough, LocalBuilder& tmpInstanceBoxingVar, LocalBuilder& tmpObjectVar, Boolean& refResultUsed, List`1 tmpBoxVars)\n"
        + "at HarmonyLib.MethodCreator.AddPostfixes(Boolean passthroughPatches)\n"
        + "at HarmonyLib.MethodCreator.CreateReplacement_Patch1(MethodCreator this)\n"
        + "at HarmonyLib.PatchFunctions.UpdateWrapper_Patch1(MethodBase original, PatchInfo patchInfo)\n"
        + "at HarmonyLib.PatchClassProcessor.ProcessPatchJob(Job job)\n"
        + "at HarmonyLib.PatchClassProcessor.ReportException(Exception exception, MethodBase original)\n";

    var h = CrashFromLog("harmony_friend", harmonyLog, new List<string> { "STS2-RitsuLib", "RitsuLib" });
    Check("Harmony 补丁失败归类为 Mod 与游戏版本不兼容，并点名 DanmakuSpire",
          h != null && h.Cause.Contains("不兼容") && h.Cause.Contains("DanmakuSpire") && h.Cause.Contains("Harmony"),
          h?.Cause ?? "");
    Check("结论带出目标方法与缺失参数",
          h != null && h.Cause.Contains("SelectCharacter") && h.Cause.Contains("characterModel"), h?.Cause ?? "");
    Check("日志点名 Mod 列表含 DanmakuSpire（且不把命名空间中间段当成 Mod）",
          h != null && h.CulpritMods.Count == 1 && h.CulpritMods[0] == "DanmakuSpire",
          string.Join(",", h?.CulpritMods ?? new List<string>()));
    Check("RitsuLib 不在补丁失败行里 → 不被当成可疑前置库",
          h != null && !h.SuspectMods.Any(s => s.Contains("RitsuLib")), string.Join(",", h?.SuspectMods ?? new List<string>()));

    Check("STS2-RitsuLib 归一化为 RitsuLib", GameCrashAnalyzer.NormalizePrereqName("STS2-RitsuLib") == "RitsuLib");
    var dedup = GameCrashAnalyzer.DetectSuspectMods(
        new List<string>
        {
            "[ERROR] [RitsuLib] MissingMethodException: Method not found",
            "[ERROR] [STS2-RitsuLib] something failed"
        },
        new GameCrashContext { PrerequisiteMods = new List<string> { "STS2-RitsuLib", "RitsuLib" } });
    Check("同一前置库的目录名与 mod id 合并成一条",
          dedup.Count == 1 && dedup[0].Equals("RitsuLib", StringComparison.OrdinalIgnoreCase), string.Join(",", dedup));

    // 反向：前置库自己报 TypeLoad 时仍归到前置库不兼容，日志点名的普通 Mod 也一并带出
    var libLog =
        "System.TypeLoadException: Method 'SelectCharacter' in type 'BaseLib.BaseLibScenes.X' from assembly 'BaseLib, Version=3.4.7.0'\n"
        + "[ERROR] [SomeMod] Could not load type 'MegaCrit.Sts2.Core.Models.SingletonModel' from assembly 'sts2'.\n";
    var libA = CrashFromLog("harmony_lib", libLog, new List<string> { "BaseLib" });
    Check("前置库自身的 TypeLoad 仍归到前置库不兼容",
          libA != null && libA.Cause.Contains("不兼容") && libA.Cause.Contains("BaseLib"), libA?.Cause ?? "");
    Check("日志点名的普通 Mod 也一并列出",
          libA != null && libA.Cause.Contains("SomeMod") && libA.CulpritMods.Contains("SomeMod"), libA?.Cause ?? "");
}

Console.WriteLine("\n[1.9.29 · 联机消息异常崩溃归类（not a valid message ID）]");
{
    GameCrashAnalysis? CrashFromLog(string name, string text, List<string>? prereqs = null,
        int? exitCode = unchecked((int)0xC0000005))
    {
        var dir = Path.Combine(samples, "crash_" + name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var log = Path.Combine(dir, "godot.log");
        File.WriteAllText(log, text, Encoding.UTF8);
        return GameCrashAnalyzer.Analyze(new GameCrashContext
        {
            Crashed = true, ExitCode = exitCode, Modded = true,
            GodotLogPath = log, PrerequisiteMods = prereqs ?? new List<string>()
        });
    }

    var netLog =
        "[ERROR] Received message with length 76 and first byte 66 that is not a valid message ID!\n"
        + "at MegaCrit.Sts2.Core.Multiplayer.NetMessageBus.TryDeserializeMessage_Patch1(NetMessageBus this, Byte[] packetBytes, INetMessage& message, Nullable`1& overrideSenderId)\n"
        + "at MegaCrit.Sts2.Core.Multiplayer.NetClientGameService.OnPacketReceived_Patch1(NetClientGameService this, UInt64 senderId, Byte[] packetBytes, NetTransferMode mode, Int32 channel)\n"
        + "at MegaCrit.Sts2.Core.Multiplayer.Transport.Steam.SteamUtil.ProcessMessages(HSteamNetConnection conn, INetHandler handler, Logger logger)\n"
        + "at MegaCrit.Sts2.Core.Multiplayer.NetClientGameService.Update()\n"
        + "at MegaCrit.Sts2.Core.Nodes.NRun._Process_Patch1(NRun this, Double delta)\n"
        + "at Godot.Node.InvokeGodotClassMethod(godot_string_name& method, NativeVariantPtrArgs args, godot_variant& ret)\n"
        + "at Godot.Control.InvokeGodotClassMethod(godot_string_name& method, NativeVariantPtrArgs args, godot_variant& ret)\n";
    var n = CrashFromLog("net_msg", netLog, new List<string> { "RitsuLib" });
    Check("联机消息 ID 无效 → 归类为联机网络消息异常",
          n != null && n.Cause.Contains("联机") && n.Cause.Contains("消息"), n?.Cause ?? "");
    Check("不落进 0xC0000005 兜底", n != null && !n.Cause.Contains("0xC0000005"), n?.Cause ?? "");
    Check("RitsuLib 不在联机失败行里 → 不被当成可疑前置库",
          n != null && n.SuspectMods.Count == 0, string.Join(",", n?.SuspectMods ?? new List<string>()));
    Check("给出联机双方核对 Mod 与版本的建议",
          n != null && n.Suggestions.Any(s => s.Contains("Mod") && s.Contains("版本")),
          string.Join(" | ", n?.Suggestions ?? new List<string>()));

    // 反向：普通单机崩溃栈里出现 NetMessageBus 以外的 0xC0000005 仍走兜底
    var plain = CrashFromLog("net_plain", "normal startup line\n");
    Check("无证据的 0xC0000005 仍走退出码兜底",
          plain != null && plain.Cause.Contains("0xC0000005"), plain?.Cause ?? "");
}

Console.WriteLine("\n[1.9.30 · 启动器自身更新检查]");
{
    Check("版本号规整：去掉 v 前缀", LauncherUpdateService.NormalizeVersion("v1.9.30") == "1.9.30");
    Check("版本号规整：去掉预发布后缀", LauncherUpdateService.NormalizeVersion("1.9.30-beta+1") == "1.9.30");
    Check("版本比较：1.10.0 > 1.9.30", LauncherUpdateService.CompareVersions("1.10.0", "1.9.30") > 0);
    Check("版本比较：v1.9.30 == 1.9.30", LauncherUpdateService.CompareVersions("v1.9.30", "1.9.30") == 0);
    Check("版本比较：1.9.29 < 1.9.30", LauncherUpdateService.CompareVersions("1.9.29", "1.9.30") < 0);
    Check("版本比较：补零后 1.9 == 1.9.0", LauncherUpdateService.CompareVersions("1.9", "1.9.0") == 0);
    Check("Releases 地址指向作者仓库",
          LauncherUpdateService.ReleasesUrl == "https://github.com/WKAIYU/SlaytheSpire-2-launcher/releases");
    Check("最新 Release 接口地址正确",
          LauncherUpdateService.LatestApiUrl == "https://api.github.com/repos/WKAIYU/SlaytheSpire-2-launcher/releases/latest");

    // 附件挑选：优先 Setup.exe，忽略便携版 zip
    var assets = new List<(string Name, string Url, long Size)>
    {
        ("StS2Launcher-1.9.31-Portable.zip", "https://example.com/portable.zip", 100),
        ("StS2Launcher-1.9.31-Setup.exe", "https://example.com/setup.exe", 200),
        ("notes.txt", "https://example.com/notes.txt", 1),
    };
    var pick = LauncherUpdateService.SelectInstallerAsset(assets);
    Check("附件挑选优先 Setup.exe",
          pick.HasValue && pick.Value.Name == "StS2Launcher-1.9.31-Setup.exe" && pick.Value.Url == "https://example.com/setup.exe",
          pick?.Name ?? "null");

    var onlyExe = LauncherUpdateService.SelectInstallerAsset(new List<(string Name, string Url, long Size)>
    {
        ("StS2Launcher-1.9.31-Portable.zip", "https://example.com/portable.zip", 100),
        ("StS2Launcher.exe", "https://example.com/launcher.exe", 200),
    });
    Check("没有 Setup 附件时退回任意 exe", onlyExe.HasValue && onlyExe.Value.Name == "StS2Launcher.exe", onlyExe?.Name ?? "null");

    var onlyZip = LauncherUpdateService.SelectInstallerAsset(new List<(string Name, string Url, long Size)>
    {
        ("StS2Launcher-1.9.31-Portable.zip", "https://example.com/portable.zip", 100),
    });
    Check("只有便携版 zip 时不自动安装", !onlyZip.HasValue);
    Check("空附件列表返回 null", !LauncherUpdateService.SelectInstallerAsset(null).HasValue);

    // 无下载地址时给出明确失败信息
    var noUrl = await LauncherUpdateService.DownloadInstallerAsync(new LauncherUpdateResult { LatestVersion = "1.9.31" });
    Check("缺少安装包地址时下载失败并提示", !noUrl.Ok && noUrl.Message.Contains("前往下载"), noUrl.Message);
}

Console.WriteLine("\n[1.9.32 · 尖塔补给站健康检查改用 /health 状态页]");
{
    Check("地址指向 /health 页", ModDownloadService.ApricityHealthUrl == "https://workshop.apricityx.top/health");

    var okHtml = "<section class=\"is-operational health-banner\"><h2>所有系统运行正常</h2>" +
                 "<p>站点核心服务与 Steam 上游链路均响应正常，可正常检索与下载模组。</p>" +
                 "<dl><div><dt>近 24 小时综合可用率</dt><dd>99.97%</dd></div>" +
                 "<div><dt>正常组件</dt><dd>5 / 5</dd></div></dl>";
    var h1 = ModDownloadService.ParseApricityHealth(okHtml);
    Check("运行正常页面 → Ok", h1.State == LineHealthState.Ok && h1.Detail == "运行正常", h1.Tooltip);
    Check("提示里带标题、可用率与组件数",
          h1.Tooltip.Contains("所有系统运行正常") && h1.Tooltip.Contains("99.97%") && h1.Tooltip.Contains("5 / 5"),
          h1.Tooltip);

    var degHtml = "<section class=\"is-degraded health-banner\"><h2>部分服务性能降级</h2><p>Steam 创意工坊社区响应较慢。</p>";
    var h2 = ModDownloadService.ParseApricityHealth(degHtml);
    Check("降级页面 → Degraded", h2.State == LineHealthState.Degraded && h2.Tooltip.Contains("部分服务性能降级"), h2.Tooltip);

    var outHtml = "<section class=\"is-outage health-banner\"><h2>核心服务中断</h2><p>后端 API 无响应。</p>";
    var h3 = ModDownloadService.ParseApricityHealth(outHtml);
    Check("中断页面 → Down", h3.State == LineHealthState.Down && h3.Detail == "服务中断", h3.Tooltip);

    var payloadOnly = "\"overallStatus\":5,\"OPERATIONAL\",\"所有系统运行正常\",\"站点核心服务与 Steam 上游链路均响应正常。\"";
    var h4 = ModDownloadService.ParseApricityHealth(payloadOnly);
    Check("无横幅时用内嵌状态兜底", h4.State == LineHealthState.Ok, h4.Tooltip);

    bool threw = false;
    try { ModDownloadService.ParseApricityHealth("<html>nothing</html>"); }
    catch (InvalidOperationException) { threw = true; }
    Check("无法识别页面内容时抛异常", threw);
}

Console.WriteLine("\n[1.9.33 · 自定义颜色推导]");
{
    var (accent, dark, soft) = ThemePalette.DeriveCustomColors(255, 0, 128);
    Check("自定义颜色：主色就是输入的 RGB", accent.R == 255 && accent.G == 0 && accent.B == 128,
          $"{accent.R},{accent.G},{accent.B}");
    Check("自定义颜色：深色比主色暗", dark.R < accent.R && dark.B < accent.B, $"{dark.R},{dark.G},{dark.B}");
    Check("自定义颜色：浅色底接近白色且带主题色倾向", soft.R > 240 && soft.G > 220 && soft.B > 240 && soft.B < 255,
          $"{soft.R},{soft.G},{soft.B}");
    var (_, lightDark, _) = ThemePalette.DeriveCustomColors(255, 255, 255);
    double lum = 0.299 * lightDark.R + 0.587 * lightDark.G + 0.114 * lightDark.B;
    Check("自定义颜色：极浅颜色时深色自动压暗保证可读", lum <= 152, $"lum={lum:F1}");
    var (clamped, _, _) = ThemePalette.DeriveCustomColors(999, -5, 128);
    Check("自定义颜色：越界 RGB 自动夹到 0-255", clamped.R == 255 && clamped.G == 0 && clamped.B == 128);
}

Console.WriteLine("\n[1.9.36 · 崩溃分析：每日挑战成绩上传失败 + 忽略上一局旧日志]");
{
    GameCrashAnalysis? CrashWithLog(string name, string text, DateTime? startedUtc, DateTime logWriteUtc, int? exitCode)
    {
        var dir = Path.Combine(samples, "crash_" + name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var log = Path.Combine(dir, "godot.log");
        File.WriteAllText(log, text, Encoding.UTF8);
        File.SetLastWriteTimeUtc(log, logWriteUtc);
        return GameCrashAnalyzer.Analyze(new GameCrashContext
        {
            Crashed = true, ExitCode = exitCode, Modded = true,
            GodotLogPath = log, StartedUtc = startedUtc,
            PrerequisiteMods = new List<string> { "RitsuLib" }
        });
    }

    const string scoreLog =
        "ERROR: Invalid Task ID\n"
        + "   at: wait_for_task_completion (core/object/worker_thread_pool.cpp:418)\n"
        + "[ERROR] System.IO.IOException: Steam score upload failed!\n"
        + "   at MegaCrit.Sts2.Core.Platform.Steam.SteamLeaderboardStrategy.UploadLocalScore(ILeaderboardHandle handleInterface, Int32 score, IReadOnlyList`1 userIds)\n"
        + "   at MegaCrit.Sts2.Core.Daily.DailyRunUtility.UploadScore(DateTimeOffset time, Int32 score, List`1 players)\n"
        + "   at MegaCrit.Sts2.Core.Helpers.TaskHelper.LogTaskExceptions(Task task)\n"
        + "   at System.Threading.ExecutionContext.RunInternal(ExecutionContext executionContext, ContextCallback callback, Object state)\n";

    var now = DateTime.UtcNow;
    var fresh = CrashWithLog("score_fresh", scoreLog, now, now.AddSeconds(3), unchecked((int)0xC0000005));
    Check("每日挑战成绩上传失败 → 归类为 Steam 排行榜成绩上传失败",
          fresh != null && fresh.Cause.Contains("成绩上传") && fresh.Cause.Contains("Steam score upload failed"),
          fresh?.Cause ?? "");
    Check("成绩上传失败不再落进 0xC0000005 兜底",
          fresh != null && !fresh.Cause.Contains("但日志里没留下"), fresh?.Cause ?? "");
    Check("成绩上传失败建议点名联机补丁 / steam_api64",
          fresh != null && fresh.Suggestions.Any(s => s.Contains("联机补丁") && s.Contains("steam_api64")),
          string.Join(" | ", fresh?.Suggestions ?? new List<string>()));
    Check("成绩上传失败不误报前置库与 Mod",
          fresh != null && fresh.SuspectMods.Count == 0 && fresh.CulpritMods.Count == 0,
          string.Join(",", fresh?.SuspectMods ?? new List<string>()) + " / " + string.Join(",", fresh?.CulpritMods ?? new List<string>()));

    // 上一局的旧日志：本次启动（now）之后 godot.log 没被写过 → 旧日志里的报错必须忽略
    var stale = CrashWithLog("score_stale", scoreLog, now, now.AddMinutes(-10), unchecked((int)0xC0000005));
    Check("旧日志（本次启动没写过）里的报错不作为证据", stale != null && stale.Evidence.Count == 0,
          string.Join(" | ", stale?.Evidence ?? new List<string>()));
    Check("旧日志场景按 0xC0000005 启动阶段崩溃归类",
          stale != null && stale.Cause.Contains("0xC0000005") && stale.Cause.Contains("没写出新日志"),
          stale?.Cause ?? "");
    Check("旧日志场景建议先禁用最近启用 / 更新的 Mod",
          stale != null && stale.Suggestions.Any(s => s.Contains("最近启用") || s.Contains("启动阶段")),
          string.Join(" | ", stale?.Suggestions ?? new List<string>()));
    Check("旧日志里的成绩上传失败不会污染本次结论",
          stale != null && !stale.Cause.Contains("成绩上传") && stale.CulpritMods.Count == 0,
          stale?.Cause ?? "");

    // 同一份新日志里既有成绩上传失败又有真正的致命栈：致命栈优先
    var fatal = CrashWithLog("score_fatal", scoreLog + "Fatal error. 0xC0000005\n   at MegaCrit.Sts2.Core.Nodes.NGame.InitializePlatform()\n",
        now, now.AddSeconds(3), unchecked((int)0xC0000005));
    Check("同时有致命栈时归到 .NET 运行时崩溃而不是成绩上传失败",
          fatal != null && fatal.Cause.Contains(".NET 运行时"), fatal?.Cause ?? "");

    // HasFreshGameLog 直接校验
    var freshDir = Path.Combine(samples, "crash_fresh_check");
    if (Directory.Exists(freshDir)) Directory.Delete(freshDir, true);
    Directory.CreateDirectory(freshDir);
    var freshLog = Path.Combine(freshDir, "godot.log");
    File.WriteAllText(freshLog, "x", Encoding.UTF8);
    File.SetLastWriteTimeUtc(freshLog, now.AddSeconds(2));
    Check("HasFreshGameLog：启动后写过 → 新鲜",
          GameCrashAnalyzer.HasFreshGameLog(new GameCrashContext { GodotLogPath = freshLog, StartedUtc = now }));
    File.SetLastWriteTimeUtc(freshLog, now.AddMinutes(-5));
    Check("HasFreshGameLog：启动后没写过 → 旧日志",
          !GameCrashAnalyzer.HasFreshGameLog(new GameCrashContext { GodotLogPath = freshLog, StartedUtc = now }));
    Check("HasFreshGameLog：未提供启动时间时不过滤（兼容旧调用）",
          GameCrashAnalyzer.HasFreshGameLog(new GameCrashContext { GodotLogPath = freshLog }));
}

Console.WriteLine("\n[1.9.37 · 崩溃分析读取 Windows 错误报告（WER）定位出错模块]");
{
    const string werXml =
        "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System>"
        + "<Provider Name='Application Error'/><EventID>1000</EventID>"
        + "<TimeCreated SystemTime='2027-01-01T09:12:16.5936744Z'/></System><EventData>"
        + "<Data Name='AppName'>SlayTheSpire2.exe</Data><Data Name='ModuleName'>SlayTheSpire2.exe</Data>"
        + "<Data Name='ExceptionCode'>c0000005</Data><Data Name='FaultingOffset'>0000000000a6f581</Data>"
        + "<Data Name='ProcessId'>0x6a00</Data><Data Name='AppPath'>D:\\GAME\\SlayTheSpire2.exe</Data>"
        + "</EventData></Event>"
        + "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System>"
        + "<Provider Name='Application Error'/><EventID>1000</EventID>"
        + "<TimeCreated SystemTime='2027-01-01T09:00:00.0000000Z'/></System><EventData>"
        + "<Data Name='AppName'>OtherApp.exe</Data><Data Name='ModuleName'>OtherApp.exe</Data>"
        + "<Data Name='ExceptionCode'>c0000005</Data><Data Name='FaultingOffset'>0000000000001234</Data>"
        + "<Data Name='ProcessId'>0x10</Data></EventData></Event>";

    var parsed = WerCrashLog.ParseEvents(werXml, "SlayTheSpire2.exe");
    Check("WER 解析：按应用名过滤，只留游戏崩溃记录", parsed.Count == 1, parsed.Count.ToString());
    Check("WER 解析：出错模块 / 异常代码 / 偏移 / PID 正确",
          parsed.Count == 1 && parsed[0].ModuleName == "SlayTheSpire2.exe"
          && parsed[0].ExceptionCode == "c0000005" && parsed[0].FaultOffset == "0000000000a6f581"
          && parsed[0].ProcessId == 0x6a00,
          parsed.Count == 1 ? $"{parsed[0].ModuleName} {parsed[0].ExceptionCode} {parsed[0].FaultOffset} {parsed[0].ProcessId}" : "");
    Check("WER 解析：时间按 UTC 解析",
          parsed.Count == 1 && parsed[0].TimeUtc == new DateTime(2027, 1, 1, 9, 12, 16, 593, DateTimeKind.Utc).AddTicks(6744),
          parsed.Count == 1 ? parsed[0].TimeUtc.ToString("o") : "");

    Check("偏移格式化：去掉前导零并加 0x", GameCrashAnalyzer.FormatHexOffset("0000000000a6f581") == " +0xa6f581");
    Check("偏移格式化：0x 前缀也兼容", GameCrashAnalyzer.FormatHexOffset("0x1234") == " +0x1234");
    Check("偏移格式化：空值返回空串", GameCrashAnalyzer.FormatHexOffset("") == "");
    Check("代理模块识别：winmm.dll / steam_api64.dll 是代理", GameCrashAnalyzer.IsProxyModuleName("winmm.dll") && GameCrashAnalyzer.IsProxyModuleName("steam_api64.dll"));
    Check("代理模块识别：d3d12.dll 不算代理", !GameCrashAnalyzer.IsProxyModuleName("d3d12.dll"));

    GameCrashAnalysis? CrashWithWer(string name, string module, string offset, bool staleLog = true)
    {
        var dir = Path.Combine(samples, "crash_" + name);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var log = Path.Combine(dir, "godot.log");
        File.WriteAllText(log, "ERROR: Invalid Task ID\n[ERROR] System.IO.IOException: Steam score upload failed!\n", Encoding.UTF8);
        var now = DateTime.UtcNow;
        File.SetLastWriteTimeUtc(log, staleLog ? now.AddMinutes(-10) : now.AddSeconds(3));
        return GameCrashAnalyzer.Analyze(new GameCrashContext
        {
            Crashed = true, ExitCode = unchecked((int)0xC0000005), Modded = true,
            GodotLogPath = log, StartedUtc = now,
            WerCrashes = new List<WerCrashInfo>
            {
                new() { AppName = "SlayTheSpire2.exe", ModuleName = module, ExceptionCode = "c0000005",
                        FaultOffset = offset, ProcessId = 1234, TimeUtc = now }
            }
        });
    }

    var self = CrashWithWer("wer_self", "SlayTheSpire2.exe", "0000000000a6f581");
    Check("主程序自身崩溃 → 结论含 WER 模块与偏移",
          self != null && self.Cause.Contains("SlayTheSpire2.exe") && self.Cause.Contains("+0xa6f581")
          && self.Cause.Contains("Windows 错误报告"), self?.Cause ?? "");
    Check("主程序自身崩溃 → 不再出现「日志点名 Mod」",
          self != null && self.CulpritMods.Count == 0 && self.Evidence.Count == 0,
          string.Join(",", self?.CulpritMods ?? new List<string>()));
    Check("主程序自身崩溃 → 建议先试联机补丁与渲染驱动",
          self != null && self.Suggestions.Any(s => s.Contains("联机补丁")) && self.Suggestions.Any(s => s.Contains("渲染驱动")),
          string.Join(" | ", self?.Suggestions ?? new List<string>()));
    Check("主程序自身崩溃 → 说明崩溃呈间歇性、可多试几次",
          self != null && self.Suggestions.Any(s => s.Contains("间歇性") || s.Contains("多试几次")),
          string.Join(" | ", self?.Suggestions ?? new List<string>()));

    var proxy = CrashWithWer("wer_proxy", "winmm.dll", "0000000000001234");
    Check("代理 DLL 崩溃 → 结论点名 winmm.dll 并建议关闭联机补丁",
          proxy != null && proxy.Cause.Contains("winmm.dll")
          && proxy.Suggestions.Any(s => s.Contains("联机补丁") && s.Contains("winmm.dll")),
          (proxy?.Cause ?? "") + " || " + string.Join(" | ", proxy?.Suggestions ?? new List<string>()));

    var drv = CrashWithWer("wer_drv", "nvwgf2umx.dll", "00000000000abcde");
    Check("显卡驱动模块崩溃 → 建议更新显卡驱动并切换渲染驱动",
          drv != null && drv.Cause.Contains("nvwgf2umx.dll")
          && drv.Suggestions.Any(s => s.Contains("显卡驱动") && s.Contains("渲染驱动")),
          (drv?.Cause ?? "") + " || " + string.Join(" | ", drv?.Suggestions ?? new List<string>()));
}

Console.WriteLine($"\n结果：{pass} 通过 / {fail} 失败");
return fail == 0 ? 0 : 1;

// 造一个只含「文件表」的假 Godot pck（v2 头 + 目录区），供美化包识别用例使用。
// 布局与真实 pck 一致：magic(4) 版本(4) 引擎版本(12) 标志(4) file_base(8) 目录偏移(8)，
// 目录区 = 条目数(4) + 每条目 [路径长度(4) 路径(补齐4字节) 数据偏移(8) 长度(8) md5(16) 标志(4)]。
static void WriteFakePck(string path, List<(string Name, long Size)> entries)
{
    using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
    using var w = new BinaryWriter(fs);
    w.Write(new[] { (byte)'G', (byte)'D', (byte)'P', (byte)'C' });
    w.Write((uint)2);          // pck 格式版本
    w.Write((uint)4); w.Write((uint)5); w.Write((uint)1);   // 引擎版本
    w.Write((uint)0);          // pack_flags
    w.Write((long)40);         // file_base
    w.Write((long)40);         // 目录区偏移
    w.Write((uint)entries.Count);
    long offset = 4096;
    foreach (var (name, size) in entries)
    {
        var raw = Encoding.UTF8.GetBytes(name);
        int len = raw.Length + 1;
        len = (len + 3) / 4 * 4;
        var padded = new byte[len];
        Array.Copy(raw, padded, raw.Length);
        w.Write((uint)len);
        w.Write(padded);
        w.Write(offset);       // 数据偏移（解析不读数据，随便给）
        w.Write(size);
        w.Write(new byte[16]); // md5
        w.Write((uint)0);      // 条目标志
        offset += size;
    }
}

// 造一张纯色 PNG，用于头图裁切用例（任意尺寸都行，裁切会取中间的正方形）。
static byte[] MakePng(int w, int h)
{
    var visual = new System.Windows.Media.DrawingVisual();
    using (var dc = visual.RenderOpen())
        dc.DrawRectangle(System.Windows.Media.Brushes.SteelBlue, null,
            new System.Windows.Rect(0, 0, w, h));
    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
        w, h, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
    rtb.Render(visual);
    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
    using var ms = new MemoryStream();
    enc.Save(ms);
    return ms.ToArray();
}
