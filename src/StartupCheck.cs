using System.Collections.Generic;
using System.IO;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// 启动期路径自检：把原来只在「点启动按钮」才暴露的问题提前到窗口打开前。
/// 纯 System.IO，不依赖 WPF；返回空串表示一切正常。
/// 自检是非阻断的 —— 即使缺游戏 exe 也照样打开窗口，只在状态条提示。
/// </summary>
public static class StartupCheck
{
    public static string Run()
    {
        var issues = new List<string>();

        if (!File.Exists(Paths.GameExe))
            issues.Add("未找到 SlayTheSpire2.exe —— 到「游戏本体」页导入本体包，或把启动器放到游戏根目录");

        if (!File.Exists(Paths.SevenZipExe))
            issues.Add("缺少 launcher_tools\\7z.exe，rar/7z 导入将不可用");

        try { Log.Write("启动期路径自检完成"); }
        catch { issues.Add("游戏目录不可写，日志 / 配置可能无法保存"); }

        return issues.Count == 0 ? "" : "⚠ " + string.Join("；", issues);
    }
}
