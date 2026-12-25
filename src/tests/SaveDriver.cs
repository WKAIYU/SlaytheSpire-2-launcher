// 存档工具命令行驱动
using Sts2Launcher.Services;
if (args.Length == 0) { Console.WriteLine("unlock | export"); return 1; }
if (args[0] == "unlock")
{
    var r = SaveService.UnlockProgress();
    Console.WriteLine($"成功={r.Ok}\n{r.Message}\n{string.Join("\n", r.Notes)}");
    return r.Ok ? 0 : 1;
}
if (args[0] == "export")
{
    var r = SaveService.Export();
    Console.WriteLine($"成功={r.Ok}\n{r.Message}");
    return r.Ok ? 0 : 1;
}
return 1;
