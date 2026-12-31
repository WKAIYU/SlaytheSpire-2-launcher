using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Sts2Launcher.Models;

namespace Sts2Launcher;

/// <summary>
/// 防「代理 DLL」：绿色版 / SteamFix 之类破解补丁常用 winmm.dll、version.dll 等
/// 名字顶替系统库，靠它们劫持游戏进程。启动器和游戏放在同一个目录，
/// Windows 的 DLL 搜索顺序又是「先找 exe 所在目录」，于是这些代理会被加载进启动器。
/// 它们的原生初始化线程不认非游戏进程，会把启动器直接打崩
/// （WER 里是 0xc0000409 / BEX64，模块 KERNEL32，异常线程不是托管线程）。
///
/// 对策：在模块初始化阶段（Main 之前、任何代码碰这些库之前）先把系统目录里的
/// 正版同名 DLL 加载进来。之后凡是按名字解析都会命中已加载的模块，
/// 目录里那份代理就没机会加载，而游戏自己启动时该用代理还是照用。
/// </summary>
internal static class NativePreload
{
    private const uint LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x0000_0800;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibraryEx(string lpLibFileName, IntPtr hFile, uint dwFlags);

    /// <summary>破解补丁最常顶替的系统库名字（也是游戏目录里最容易出现的）。</summary>
    private static readonly string[] ProxyNames =
    {
        "winmm.dll", "version.dll", "dwmapi.dll", "dbghelp.dll", "msacm32.dll",
        "d3d9.dll", "d3d11.dll", "dxgi.dll", "opengl32.dll",
        "xinput1_3.dll", "xinput9_1_0.dll"
    };

    /// <summary>本次启动实际「抢注」掉的代理（用于状态条提示）。</summary>
    internal static string[] Neutralized { get; private set; } = Array.Empty<string>();

    [ModuleInitializer]
    internal static void Init()
    {
        try
        {
            var dir = AppContext.BaseDirectory;
            var hit = ProxyNames
                .Where(n => File.Exists(Path.Combine(dir, n)))
                .Where(n =>
                {
                    var sys = Path.Combine(Environment.SystemDirectory, n);
                    return File.Exists(sys) &&
                           LoadLibraryEx(sys, IntPtr.Zero, LOAD_LIBRARY_SEARCH_SYSTEM32) != IntPtr.Zero;
                })
                .ToArray();
            Neutralized = hit;
            Log.Write($"[代理DLL] 目录={dir} 命中={hit.Length} 明细={string.Join(",", hit)}");
        }
        catch (Exception ex)
        {
            // 预加载失败不影响启动，最坏情况是回到原来的行为
            try { Log.Write("[代理DLL] 预加载异常: " + ex); } catch { }
        }
    }
}
