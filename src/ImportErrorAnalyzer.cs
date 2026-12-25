using System;
using System.Collections.Generic;
using System.Linq;

namespace Sts2Launcher.Services;

/// <summary>
/// 对某条导入失败的原始错误消息做「归类 + 给出可操作建议」。
/// 纯逻辑、无 WPF 依赖，主程序与测试工程都能编译。
/// </summary>
public sealed class ErrorAnalysis
{
    /// <summary>弹窗标题。</summary>
    public string Title { get; init; } = "导入出错";

    /// <summary>归类后的「出错原因」一句话描述。</summary>
    public string Cause { get; init; } = "未知错误";

    /// <summary>可操作的解决建议（每条一句）。</summary>
    public List<string> Suggestions { get; init; } = new();

    /// <summary>原始错误消息原文，便于用户复制反馈。</summary>
    public string RawMessage { get; init; } = "";

    /// <summary>true=错误（红色），false=警告/提示（绿色）。</summary>
    public bool IsError { get; init; } = true;
}

/// <summary>
/// 导入错误分析器。按「越具体越靠前」的顺序匹配关键词（中英文都识别），
/// 命中即返回对应原因与建议；都不命中则返回「未知错误」兜底建议。
/// </summary>
public static class ImportErrorAnalyzer
{
    private sealed record Rule(Func<string, bool> Match, string Cause, bool IsError, string[] Suggestions);

    private static readonly Rule[] Rules =
    {
        // 1) 文件被其它进程占用（锁文件）
        new(m => HasAny(m,
                "另一进程", "正由另一进程使用", "正在使用", "被占用",
                "used by another process", "being used", "in use by another"),
            "文件被其它程序占用（锁文件）", true, new[]
            {
                "完全退出游戏、Steam、以及任何可能占用游戏目录的程序（含资源管理器预览、杀毒软件正在扫描）。",
                "打开任务管理器确认没有残留的 SlayTheSpire2.exe 进程，必要时结束它再重试。",
                "重启电脑后再试一次，可解除绝大多数文件锁。"
            }),

        // 2) 没有写入权限
        new(m => HasAny(m,
                "拒绝访问", "access is denied", "unauthorizedaccessexception",
                "没有权限", "权限不足", "denied"),
            "没有写入权限", true, new[]
            {
                "以管理员身份重新运行启动器（右键 → 以管理员身份运行）。",
                "检查目标文件是否被设为「只读」，可在文件属性里取消只读。",
                "如果游戏目录在受保护路径（如 Program Files），建议把整个游戏目录移到普通文件夹（如 D:\\sts2）。",
                "确认杀毒软件 / Windows Defender 没有拦截该目录的写入。"
            }),

        // 3) 缺少 7z 解压工具
        new(m => m.Contains("7z.exe") && HasAny(m, "不存在", "需要", "缺失", "not found", "找不到"),
            "缺少解压工具 7z.exe", true, new[]
            {
                "导入 rar / 7z 本体包需要 launcher_tools\\7z.exe。",
                "把 7z.exe 与 7z.dll 放回游戏目录下的 launcher_tools 文件夹，或改用 .zip 包导入。"
            }),

        // 4) 不是有效的游戏本体
        new(m => HasAny(m,
                "找不到 slaythespire2.exe", "找不到 slay the spire 2",
                "不是游戏本体", "游戏目录自身", "不能把游戏目录自身",
                "无法识别为游戏本体", "可能不是游戏本体"),
            "拖入的内容不是有效的游戏本体", true, new[]
            {
                "请确认拖入的是完整的游戏本体压缩包（含 SlayTheSpire2.exe 与 release_info.json）或本体文件夹。",
                "如果从网盘 / 压缩软件里直接拖出来，请先用「另存为」导出真实文件再导入。",
                "不要把已经解压到游戏目录里的本体再次拖入（会造成自我覆盖）。"
            }),

        // 5) 压缩包损坏 / 不完整
        new(m => HasAny(m,
                "损坏", "corrupt", "crc", "end of central", "central directory",
                "作为归档", "as archive", "unexpected end", "归档文件",
                "cannot open the file", "is not a zip", "not a valid zip",
                "无法作为", "归档"),
            "压缩包可能已损坏或不完整", true, new[]
            {
                "重新下载本体包 / Mod 包，下载后校验文件大小是否与来源一致。",
                "浏览器或网盘下载中断常导致损坏，建议用下载工具并开启校验。",
                "若多次损坏，换一个下载来源或分卷重新下载。"
            }),

        // 6) 磁盘空间不足
        new(m => HasAny(m,
                "not enough space", "磁盘空间不足", "空间不足",
                "there is not enough", "disk full", "设备上没有空间"),
            "磁盘空间不足", true, new[]
            {
                "清理目标磁盘空间后再试。",
                "导入本体需要先临时解压，请确保至少有本体包 2~3 倍的可用空间。"
            }),

        // 7) 文件路径过长
        new(m => HasAny(m,
                "too long", "路径太长", "path, file name, or both are too long",
                "指定的路径、文件名或两者", "超过系统限制"),
            "文件路径过长", true, new[]
            {
                "把本体包 / 文件夹放到路径更短的位置（如 D:\\sts2）。",
                "Windows 默认限制 260 字符，可减少目录嵌套层级。"
            }),

        // 8) Mod 缺少清单（警告）
        new(m => HasAny(m, "缺少", "清单", "<mod_id>", "mod_id.json"),
            "Mod 缺少 <mod_id>.json 清单（游戏不会识别）", false, new[]
            {
                "这个 Mod 没有 <mod_id>.json 清单，游戏不会把它当作 Mod 加载。",
                "确认你拿到的是完整 Mod 文件夹（含 <mod_id>.json），而不是只拖了部分文件。",
                "有些 Mod 需要把内层文件夹整体导入，而不是单个 .dll / .json 文件。"
            }),

        // 9) 不支持的文件类型
        new(m => HasAny(m, "不支持的类型", "只接受文件夹", "unsupported"),
            "不支持的文件类型", true, new[]
            {
                "只接受文件夹 / .zip / .rar / .7z / .pck / .dll / .json。",
                "如果是 exe 安装包，请先安装 / 解压它，再导入其中的 Mod 文件夹。"
            }),

        // 10) 空包 / 含不安全路径（被拒绝）
        new(m => HasAny(m, "不安全路径", "里面没有文件", "已拒绝："),
            "包内容被拒绝（空包 / 含不安全路径）", true, new[]
            {
                "压缩包是空的，或含跳出目录的危险路径（如 ../），已被安全拒绝。",
                "请重新打包 Mod，确保里面是直接的 Mod 文件 / 文件夹，没有越级路径。"
            }),

        // 11) 已安装 / 被跳过（提示）
        new(m => HasAny(m, "已经安装过了", "无需导入", "已安装更高版本", "已跳过", "已取消替换"),
            "该 Mod 被跳过（无需重复导入 / 已装更高版本）", false, new[]
            {
                "这个 Mod 已在游戏里，无需重复导入。",
                "如果是更低 / 相同版本被跳过，保留已安装的版本即可。",
                "如需强制换回旧版，先在列表里删除 / 禁用已装版本，再重新导入。"
            }),

        // 12) 所选位置不适合导入（提示）
        new(m => HasAny(m, "mods_disabled", "临时目录", "启动器组件目录",
                "游戏根目录", "不能导入游戏根目录", "已经安装过了，无需导入"),
            "所选位置不适合导入", false, new[]
            {
                "mods_disabled 里的 Mod 请直接在列表里重新勾选启用，无需重新导入。",
                "临时目录里的文件请先点「修复目录」归位。",
                "游戏根目录 / 启动器组件目录不能被当作 Mod 导入。"
            }),

        // 13) 兜底：未知错误
        new(_ => true,
            "未知错误", true, new[]
            {
                "可在「设置 → 高级 → 内置日志」打开 launcher.log 查看完整错误堆栈。",
                "把上方「原始错误信息」截图反馈，可以更精准地定位原因。"
            }),
    };

    /// <summary>分析一条原始错误消息，返回结构化的原因与建议。</summary>
    public static ErrorAnalysis Analyze(string rawMessage, string context = "")
    {
        var msg = (rawMessage ?? "").Trim();
        foreach (var rule in Rules)
        {
            if (rule.Match(msg))
            {
                var isError = rule.IsError;
                return new ErrorAnalysis
                {
                    Title = isError ? "导入失败 · 自动分析" : "导入提示",
                    Cause = rule.Cause,
                    Suggestions = rule.Suggestions.ToList(),
                    RawMessage = string.IsNullOrEmpty(context) ? msg : $"[{context}] {msg}",
                    IsError = isError
                };
            }
        }
        // 理论上不会到这（第 13 条兜底 always true）
        return new ErrorAnalysis { RawMessage = msg };
    }

    private static bool HasAny(string haystack, params string[] needles)
    {
        if (string.IsNullOrEmpty(haystack)) return false;
        var lower = haystack.ToLowerInvariant();
        foreach (var n in needles)
        {
            if (n.Length == 0) continue;
            if (lower.Contains(n.ToLowerInvariant())) return true;
        }
        return false;
    }
}
