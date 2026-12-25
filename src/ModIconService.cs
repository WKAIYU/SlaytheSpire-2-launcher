using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// Mod 列表图标：优先用 Mod 目录自带的图（icon.png 等），其次用下载页下载时缓存的头图，
/// 都没有就让 UI 画占位符（首字 + 固定色块）。
/// 缓存统一放 launcher_tools/mod_icons，不往 mods 目录里写任何文件，避免影响游戏。
/// </summary>
public static class ModIconService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    public static string CacheDir => Path.Combine(Paths.Root, "launcher_tools", "mod_icons");

    /// <summary>Mod 作者常见的图标文件名，按优先级找。</summary>
    private static readonly string[] LocalNames =
    {
        "icon.png", "icon.jpg", "icon.jpeg",
        "preview.png", "preview.jpg",
        "thumbnail.png", "thumbnail.jpg",
        "cover.png", "logo.png"
    };

    /// <summary>给列表项挂上图标（读不到就保持 null，UI 显示占位符）。只读，不改 Mod 目录。</summary>
    public static void Attach(ModItem m)
    {
        try
        {
            var path = FindLocalIcon(m.SourceDir, m.ModId) ?? CachedPath(m.DirName);
            if (path == null) return;
            m.IconImage = Load(path);
        }
        catch (Exception ex)
        {
            Log.Write($"读取 Mod 图标失败 {m.DirName}: {ex.Message}");
        }
    }

    /// <summary>在 Mod 目录里找自带图标：常见文件名 → 与目录同名 → 与清单 id 同名。</summary>
    internal static string? FindLocalIcon(string dir, string modId)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;

        foreach (var name in LocalNames)
        {
            var p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }

        foreach (var stem in new[] { Path.GetFileName(dir), modId })
        {
            if (string.IsNullOrWhiteSpace(stem)) continue;
            foreach (var ext in new[] { ".png", ".jpg", ".jpeg" })
            {
                var p = Path.Combine(dir, stem + ext);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    /// <summary>下载页缓存的头图（按 Mod 目录名存）。</summary>
    internal static string? CachedPath(string dirName)
    {
        if (string.IsNullOrWhiteSpace(dirName)) return null;
        var p = Path.Combine(CacheDir, SafeName(dirName) + ".png");
        return File.Exists(p) ? p : null;
    }

    /// <summary>目录名 → 安全文件名（去掉非法字符，避免不同 Mod 撞名）。</summary>
    internal static string SafeName(string dirName)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string((dirName ?? "").Select(c => bad.Contains(c) ? '_' : c).ToArray()).Trim();
        return s.Length == 0 ? "mod" : s;
    }

    private static ImageSource Load(string path)
    {
        // 走文件流而不是 UriSource：同一个缓存文件名在「更新 Mod」时会被覆盖，
        // 用 URI 加载可能拿到 WPF 内部缓存里的旧图。
        using var fs = File.OpenRead(path);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;   // 立刻读进内存，不锁文件
        bmp.DecodePixelWidth = 64;                    // 列表只用小图，别把大图全解出来
        bmp.StreamSource = fs;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    public static ImageSource LoadFrom(string path) => Load(path);

    /// <summary>
    /// 从下载页装完 Mod 后调用：把头图居中裁成方图存进缓存，下次扫描列表就能显示。
    /// 失败只记日志，不影响安装结果。
    /// </summary>
    public static void SaveCoverFromUrl(string dirName, string url)
    {
        _ = SaveCoverFromUrlAsync(dirName, url);
    }

    /// <summary>
    /// 下载头图 → 裁成方图 → 写缓存，返回写好的文件路径（失败返回 null）。
    /// 安装流程用 await 或回调拿到结果后回填列表图标，别让用户等到下次刷新才看到图。
    /// </summary>
    public static async Task<string?> SaveCoverFromUrlAsync(
        string dirName, string url, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(dirName) || string.IsNullOrWhiteSpace(url)) return null;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var bytes = await Http.GetByteArrayAsync(url, ct);
            var path = SaveCover(dirName, bytes);
            if (path != null) Log.Write($"已缓存 Mod 图标: {dirName} ← {url}");
            return path;
        }
        catch (Exception ex)
        {
            Log.Write($"缓存 Mod 图标失败 {dirName}: {ex.Message}");
            return null;
        }
    }

    /// <summary>本地裁切 + 写缓存（不发网络请求，便于测试）。返回缓存文件路径。</summary>
    internal static string? SaveCover(string dirName, byte[] raw, int size = 128)
    {
        try
        {
            var png = ToSquarePng(raw, size);
            if (png == null) return null;
            Directory.CreateDirectory(CacheDir);
            var path = Path.Combine(CacheDir, SafeName(dirName) + ".png");
            File.WriteAllBytes(path, png);
            return path;
        }
        catch (Exception ex)
        {
            Log.Write($"写 Mod 图标失败 {dirName}: {ex.Message}");
            return null;
        }
    }

    /// <summary>任意图片 → 居中裁切的方形 PNG（列表图标统一方形）。</summary>
    internal static byte[]? ToSquarePng(byte[] raw, int size)
    {
        using var ms = new MemoryStream(raw);
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (dec.Frames.Count == 0) return null;
        var frame = dec.Frames[0];
        int w = frame.PixelWidth, h = frame.PixelHeight;
        if (w <= 0 || h <= 0) return null;

        int side = Math.Min(w, h);
        var crop = new CroppedBitmap(frame,
            new Int32Rect((w - side) / 2, (h - side) / 2, side, side));
        var scaled = new TransformedBitmap(crop,
            new ScaleTransform((double)size / side, (double)size / side));

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(scaled));
        using var outMs = new MemoryStream();
        enc.Save(outMs);
        return outMs.ToArray();
    }
}

/// <summary>
/// 占位符底色：固定调色板 + 目录名哈希，保证同一个 Mod 每次颜色都一样，
/// 又不会整列全是同一个色块。
/// </summary>
public static class ModIconPalette
{
    private static readonly string[] Hex =
    {
        "#5B8DEF", "#7C6BE0", "#3FA97C", "#D08A3E",
        "#C25E7A", "#4A9AA8", "#8B6BC4", "#6C7A89"
    };

    private static readonly Dictionary<string, SolidColorBrush> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static Brush For(string key)
    {
        var k = key ?? "";
        lock (Cache)
        {
            if (Cache.TryGetValue(k, out var cached)) return cached;

            int hash = 0;
            foreach (var c in k) hash = (hash * 31 + c) & 0x7fffffff;
            var color = (Color)ColorConverter.ConvertFromString(Hex[hash % Hex.Length]);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            Cache[k] = brush;
            return brush;
        }
    }
}
