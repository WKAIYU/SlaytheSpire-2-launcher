using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// 游戏启动参数的唯一构造入口：渲染驱动 + nomods + 用户透传参数。
///
/// 抽成纯函数是为了让「透传参数确实进入 ArgumentList」能在 LauncherTests 里断言，
/// 也避免 GameLauncher 里再散落一份拼参数逻辑。默认（ExtraArguments 为空）时
/// 输出与 1.2.1 之前完全一致，不改变既有启动行为。
/// </summary>
public static class LaunchArguments
{
    public static List<string> Build(LauncherConfig cfg, bool modded, bool useNoModsArg)
    {
        var args = new List<string>();
        if (cfg.RenderingDriver is "d3d12" or "vulkan" or "opengl3")
        {
            args.Add("--rendering-driver");
            args.Add(cfg.RenderingDriver);
        }
        if (!modded && useNoModsArg) args.Add("nomods");
        args.AddRange(Parse(cfg.ExtraArguments));
        return args;
    }

    /// <summary>
    /// 按空格拆参数，双引号内可含空格；\" 表示一个字面引号。
    /// 不认识引号时保持原样（宁可多传一个 token，也不悄悄吞掉用户输入）。
    /// </summary>
    public static List<string> Parse(string? extra)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(extra)) return result;

        var buf = new System.Text.StringBuilder();
        bool quoted = false;
        bool has = false;
        for (int i = 0; i < extra.Length; i++)
        {
            char c = extra[i];
            if (c == '"')
            {
                if (i > 0 && extra[i - 1] == '\\' && buf.Length > 0)
                {
                    buf[buf.Length - 1] = '"';   // 去掉转义用的反斜杠
                    has = true;
                    continue;
                }
                quoted = !quoted;
                has = true;                     // 一对空引号也算一个空参数
                continue;
            }
            if (!quoted && char.IsWhiteSpace(c))
            {
                if (has) { result.Add(buf.ToString()); buf.Clear(); has = false; }
                continue;
            }
            buf.Append(c);
            has = true;
        }
        if (has) result.Add(buf.ToString());
        return result;
    }
}
