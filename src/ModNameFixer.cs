using System;
using System.Collections.Generic;
using System.IO;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// 把「哈希 / GUID 当目录名」的老 Mod 目录改成清单里的名字。
///
/// 起因：早期下载用 GUID 给临时文件命名，导入时又拿文件名当目录名，
/// 于是 mods 里出现 <c>34a5cd68af4643eebef4a8ee09e2a107</c> 这种目录，
/// 在资源管理器里就是「一串数字+字母」，看着跟乱码一样。
/// 这里只在启动时扫一遍，**只动名字明显是哈希的目录**，其余一律不碰；
/// 改名后调用方负责把配置里的 Mod 加载顺序一起改过来。
/// </summary>
public static class ModNameFixer
{
    /// <summary>修一遍，返回 (旧目录名, 新目录名) 列表。</summary>
    public static List<(string From, string To)> FixNoiseNames()
    {
        var done = new List<(string, string)>();
        foreach (var root in new[] { Paths.ModsDir, Paths.DisabledDir })
        {
            if (!Directory.Exists(root)) continue;

            string[] dirs;
            try { dirs = Directory.GetDirectories(root); }
            catch { continue; }

            foreach (var dir in dirs)
            {
                try
                {
                    var name = Path.GetFileName(dir);
                    if (!PathSafety.LooksLikeNoiseName(name)) continue;
                    if (!ModScanner.HasManifest(dir)) continue;      // 空目录 / 不像 Mod，不动

                    var display = ModScanner.Identify(dir, false).DisplayName;
                    if (string.IsNullOrWhiteSpace(display) || PathSafety.LooksLikeNoiseName(display)) continue;

                    var target = PathSafety.UniquePath(
                        Path.Combine(root, PathSafety.SanitizeName(display)));
                    if (string.Equals(target, dir, StringComparison.OrdinalIgnoreCase)) continue;

                    Directory.Move(dir, target);
                    var to = Path.GetFileName(target);
                    done.Add((name, to));
                    Log.Write($"Mod 目录改名: {name} → {to}");
                }
                catch (Exception ex)
                {
                    Log.Write("Mod 目录改名失败 " + Path.GetFileName(dir) + ": " + ex.Message);
                }
            }
        }
        return done;
    }
}
