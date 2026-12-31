// 本体导入 / 回滚的命令行驱动（供端到端验证使用）。
// 用法：
//   PkgDriver.exe install <包路径>
//   PkgDriver.exe rollback <备份目录>
//   PkgDriver.exe info
using System.IO;
using Sts2Launcher.Models;
using Sts2Launcher.Services;

if (args.Length == 0)
{
    Console.WriteLine("用法: install <包> | rollback <备份目录> | info");
    return 1;
}

switch (args[0])
{
    case "install":
    {
        var pkg = args[1];
        Console.WriteLine("导入: " + pkg);
        var r = GamePackageService.Install(pkg, out var info);
        Console.WriteLine($"成功={r.Ok}");
        Console.WriteLine($"版本: {r.CurrentVersion} -> {r.NewVersion}  (升级={r.IsUpgrade} 降级={r.IsDowngrade} 同版={r.SameVersion})");
        Console.WriteLine($"覆盖={r.ReplacedFiles} 清理={r.RemovedFiles}");
        Console.WriteLine($"备份={r.BackupDir}");
        Console.WriteLine("备注: " + string.Join(" | ", r.Notes));
        Console.WriteLine("消息: " + r.Message);
        return r.Ok ? 0 : 1;
    }
    case "rollback":
    {
        var (ok, msg) = GamePackageService.Rollback(args[1]);
        Console.WriteLine($"成功={ok}  {msg}");
        return ok ? 0 : 1;
    }
    case "info":
    {
        Console.WriteLine("根目录: " + Paths.Root);
        Console.WriteLine("当前版本: " + GameInfo.Version);
        Console.WriteLine("备份列表:");
        foreach (var b in GamePackageService.ListBackups())
            Console.WriteLine("  " + b);
        return 0;
    }
    default:
        Console.WriteLine("未知命令");
        return 1;
}
