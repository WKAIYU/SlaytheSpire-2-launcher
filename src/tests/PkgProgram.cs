using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Sts2Launcher.Models;
using Sts2Launcher.Services;

int pass = 0, fail = 0;

void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine((ok ? "  PASS  " : "  FAIL  ") + name + (detail.Length > 0 ? "   | " + detail : ""));
    if (ok) pass++; else fail++;
}

var root = Paths.Root;
Console.WriteLine($"沙箱根目录: {root}\n");
Console.WriteLine("SANDBOX_ENV=[" + (Environment.GetEnvironmentVariable("STS2_LAUNCHER_ROOT") ?? "(null)") + "]");
if (!Directory.Exists(Path.Combine(root, "data_sts2_windows_x86_64")))
{
    Console.WriteLine("沙箱未就绪：STS2_LAUNCHER_ROOT 未生效（root=" + root + "）");
    return 2;
}


// ---------- 准备沙箱：模拟一个旧版游戏目录 ----------
void Reset()
{
    if (Directory.Exists(root)) Directory.Delete(root, true);
    Directory.CreateDirectory(Path.Combine(root, "data_sts2_windows_x86_64"));
    File.WriteAllText(Path.Combine(root, "SlayTheSpire2.exe"), "old exe");
    File.WriteAllText(Path.Combine(root, "SlayTheSpire2.pck"), "old pck");
    File.WriteAllText(Path.Combine(root, "release_info.json"),
        "{\"commit\":\"oldcommit\",\"version\":\"v0.111.0\",\"date\":\"2026-08-13\"}");
    File.WriteAllText(Path.Combine(root, "data_sts2_windows_x86_64", "sts2.dll"), "old dll");
    File.WriteAllText(Path.Combine(root, "data_sts2_windows_x86_64", "legacy.dll"), "stale");
    Directory.CreateDirectory(Path.Combine(root, "mods", "MyMod"));
    File.WriteAllText(Path.Combine(root, "mods", "MyMod", "MyMod.json"), "{}");
    Directory.CreateDirectory(Path.Combine(root, "mods_disabled"));
    File.WriteAllText(Path.Combine(root, "mods_disabled", "X.json"), "{}");
    File.WriteAllText(Path.Combine(root, "Sts2Launcher.exe"), "launcher");
    File.WriteAllText(Path.Combine(root, "launcher_config.json"), "{}");
}

// ---------- 造一个本体包 ----------
string MakePkg(string version, string extra = "newlib.dll")
{
    var pkg = Path.Combine(Path.GetTempPath(), "pkgtest_" + Guid.NewGuid().ToString("N")[..8] + ".zip");
    var top = "Slay.the.Spire.2." + version.TrimStart('v');
    using (var z = ZipFile.Open(pkg, ZipArchiveMode.Create))
    {
        void Add(string rel, string content)
        {
            var e = z.CreateEntry(top + "/" + rel);
            using var w = new StreamWriter(e.Open(), Encoding.UTF8);
            w.Write(content);
        }
        Add("SlayTheSpire2.exe", "new exe");
        Add("SlayTheSpire2.pck", "new pck");
        Add("release_info.json",
            "{\"commit\":\"newcommit\",\"version\":\"" + version + "\",\"date\":\"2026-09-01\"}");
        Add("data_sts2_windows_x86_64/sts2.dll", "new dll");
        if (extra.Length > 0) Add("data_sts2_windows_x86_64/" + extra, "brand new");
        Add("mods/INJECTED.json", "should be skipped");
        Add("Sts2Launcher.exe", "should be skipped too");
    }
    return pkg;
}

// ================= 1. 版本比较 =================
Console.WriteLine("--- 版本比较 ---");
Check("0.112.0 > 0.111.0", GamePackageService.CompareVersions("v0.112.0", "v0.111.0") > 0);
Check("0.107.1 < 0.111.0", GamePackageService.CompareVersions("v0.107.1", "v0.111.0") < 0);
Check("0.111.0 == v0.111.0", GamePackageService.CompareVersions("v0.111.0", "v0.111.0") == 0);
Check("缺位比较 0.111 == 0.111.0", GamePackageService.CompareVersions("0.111", "0.111.0") == 0);
Check("v1.107.1 与 0.107.1 同版本", GamePackageService.CompareVersions("v1.107.1", "0.107.1") == 0);

// ================= 2. 识别本体包 =================
Console.WriteLine("\n--- 本体包识别 ---");
var pkgUp = MakePkg("v0.112.0");
Check("识别 zip 本体包", GamePackageService.LooksLikeGamePackage(pkgUp));

var notPkg = Path.Combine(Path.GetTempPath(), "notpkg_" + Guid.NewGuid().ToString("N")[..8] + ".zip");
using (var z = ZipFile.Open(notPkg, ZipArchiveMode.Create))
{
    var e = z.CreateEntry("readme.txt");
    using var w = new StreamWriter(e.Open()); w.Write("hello");
}
Check("拒绝非本体包", !GamePackageService.LooksLikeGamePackage(notPkg));

// ================= 3. 升级安装 =================
Console.WriteLine("\n--- 升级安装 ---");
Reset();
var res = GamePackageService.Install(pkgUp, out var info);
Check("安装成功", res.Ok, res.Message);
Check("识别为升级", res.IsUpgrade && !res.IsDowngrade);
Check("新版本号正确", info.Version == "v0.112.0", info.Version);
Check("exe 已更新", File.ReadAllText(Path.Combine(root, "SlayTheSpire2.exe")) == "new exe");
Check("dll 已更新", File.ReadAllText(Path.Combine(root, "data_sts2_windows_x86_64", "sts2.dll")) == "new dll");
Check("新文件已加入", File.Exists(Path.Combine(root, "data_sts2_windows_x86_64", "newlib.dll")));
Check("包外原有文件被保留(不误删绿色版附加文件)", File.Exists(Path.Combine(root, "data_sts2_windows_x86_64", "legacy.dll")));
Check("用户的 mods 保留", File.Exists(Path.Combine(root, "mods", "MyMod", "MyMod.json")));
Check("mods_disabled 保留", File.Exists(Path.Combine(root, "mods_disabled", "X.json")));
Check("包内 mods 未被注入", !File.Exists(Path.Combine(root, "mods", "INJECTED.json")));
Check("启动器 exe 未被覆盖", File.ReadAllText(Path.Combine(root, "Sts2Launcher.exe")) == "launcher");
Check("配置文件未被覆盖", File.ReadAllText(Path.Combine(root, "launcher_config.json")) == "{}");
Check("备份目录已生成", Directory.Exists(res.BackupDir) && res.BackupDir.Length > 0);
Check("备份含旧 exe", File.Exists(Path.Combine(res.BackupDir, "SlayTheSpire2.exe")));
Check("备份只含被覆盖的文件", !File.Exists(Path.Combine(res.BackupDir, "data_sts2_windows_x86_64", "legacy.dll")));
Check("release_info 已更新", File.ReadAllText(Path.Combine(root, "release_info.json")).Contains("v0.112.0"));

// ================= 4. 回滚 =================
Console.WriteLine("\n--- 回滚 ---");
var (rok, rmsg) = GamePackageService.Rollback(res.BackupDir);
Check("回滚成功", rok, rmsg);
Check("回滚后 exe 恢复旧版", File.ReadAllText(Path.Combine(root, "SlayTheSpire2.exe")) == "old exe");
Check("回滚后 legacy.dll 仍在", File.Exists(Path.Combine(root, "data_sts2_windows_x86_64", "legacy.dll")));
Check("回滚后 mods 仍在", File.Exists(Path.Combine(root, "mods", "MyMod", "MyMod.json")));
Check("回滚后新增文件被移除", !File.Exists(Path.Combine(root, "data_sts2_windows_x86_64", "newlib.dll")));
Check("回滚后 release_info 恢复", File.ReadAllText(Path.Combine(root, "release_info.json")).Contains("v0.111.0"));
Check("备份目录在游戏目录之外", !res.BackupDir.StartsWith(root + Path.DirectorySeparatorChar), res.BackupDir);

// ================= 5. 降级安装 =================
Console.WriteLine("\n--- 降级安装 ---");
Reset();
var pkgDown = MakePkg("v0.107.1");
var dres = GamePackageService.Install(pkgDown, out var dinfo);
Check("降级安装成功", dres.Ok, dres.Message);
Check("识别为降级", dres.IsDowngrade && !dres.IsUpgrade);
Check("降级有提示备注", dres.Notes.Any(n => n.Contains("降级")));

// ================= 6. 坏包容错 =================
Console.WriteLine("\n--- 坏包容错 ---");
Reset();
var broken = Path.Combine(Path.GetTempPath(), "broken_" + Guid.NewGuid().ToString("N")[..8] + ".zip");
File.WriteAllText(broken, "this is not a zip");
var bres = GamePackageService.Install(broken, out _);
Check("坏包不会崩溃", !bres.Ok && bres.Message.Length > 0, bres.Message);
Check("坏包后游戏目录仍完好", File.Exists(Path.Combine(root, "SlayTheSpire2.exe")));

// ================= 7. 保留项判定 =================
Console.WriteLine("\n--- 保留项判定 ---");
Check("mods 目录被保留", GamePackageService.IsPreserved("mods\\abc\\x.json"));
Check("mods_disabled 被保留", GamePackageService.IsPreserved("mods_disabled\\a.json"));
Check("启动器 exe 被保留", GamePackageService.IsPreserved("Sts2Launcher.exe"));
Check("launcher_config 被保留", GamePackageService.IsPreserved("launcher_config.json"));
Check("普通游戏文件不保留", !GamePackageService.IsPreserved("data_sts2_windows_x86_64\\sts2.dll"));
Check("release_info 不保留（应被覆盖）", !GamePackageService.IsPreserved("release_info.json"));

// ================= 8. 真实本体包（若提供） =================
var realPkg = Environment.GetEnvironmentVariable("PKG_PATH");
if (!string.IsNullOrWhiteSpace(realPkg) && File.Exists(realPkg))
{
    Console.WriteLine("\n--- 真实本体包 ---");
    Reset();
    Check("识别真实本体包", GamePackageService.LooksLikeGamePackage(realPkg));

    var rres = GamePackageService.Install(realPkg, out var rinfo);
    Check("真实包安装成功", rres.Ok, rres.Message);
    Check("读到包内版本", !string.IsNullOrWhiteSpace(rinfo.Version), rinfo.Version);
    Check("真实包识别为降级(0.110.1 < 0.111.0)", rres.IsDowngrade);
    Check("真实包 exe 已更新", File.ReadAllText(Path.Combine(root, "SlayTheSpire2.exe")).Length > 1000,
        File.ReadAllText(Path.Combine(root, "SlayTheSpire2.exe")).Length + " 字节");
    Check("真实包 release_info 已更新",
        File.ReadAllText(Path.Combine(root, "release_info.json")).Contains("0.110.1"));
    Check("真实包 data 目录已填充",
        Directory.GetFiles(Path.Combine(root, "data_sts2_windows_x86_64")).Length > 50,
        Directory.GetFiles(Path.Combine(root, "data_sts2_windows_x86_64")).Length + " 个文件");
    Check("真实包未覆盖用户 mods", File.Exists(Path.Combine(root, "mods", "MyMod", "MyMod.json")));
    Check("真实包未覆盖启动器", File.ReadAllText(Path.Combine(root, "Sts2Launcher.exe")) == "launcher");
    Check("真实包清理了旧 sts2.dll",
        File.ReadAllText(Path.Combine(root, "data_sts2_windows_x86_64", "sts2.dll")).Length > 1000);

    var (rrok, rrmsg) = GamePackageService.Rollback(rres.BackupDir);
    Check("真实包回滚成功", rrok, rrmsg);
    Check("回滚后 exe 恢复旧版", File.ReadAllText(Path.Combine(root, "SlayTheSpire2.exe")) == "old exe");
    Check("回滚后 mods 仍在", File.Exists(Path.Combine(root, "mods", "MyMod", "MyMod.json")));
}
else
{
    Console.WriteLine("\n--- 真实本体包：未提供 PKG_PATH，跳过 ---");
}

// 清理
foreach (var f in new[] { pkgUp, notPkg, pkgDown, broken })
    try { File.Delete(f); } catch { }

Console.WriteLine($"\n================  {pass} 通过 / {fail} 失败  ================");
return fail == 0 ? 0 : 1;
