using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// 下载页的远程图片（Mod 头图、详情大图、截图）。
/// 以前是直接给 BitmapImage 设 UriSource + CacheOption.OnLoad —— 那会在 UI 线程上
/// 同步下载并解码，一页 24 张卡片就会把窗口卡住、图一张张慢慢冒出来。
/// 现在改成：后台线程下载（带内存 + 磁盘缓存，同一个 URL 只请求一次）→ 后台解码并 Freeze
/// → 回到 UI 线程赋值，滚动和翻页都不再卡。
/// </summary>
public static class RemoteImageCache
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static readonly Dictionary<string, ImageSource> Memo = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, Task<byte[]?>> Pending = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>内存里最多留多少张，超了整体清空（重新从磁盘缓存读，代价很小）。</summary>
    private const int MemoLimit = 150;

    /// <summary>磁盘缓存最多留多少个文件，超了按写入时间删最旧的。</summary>
    private const int DiskLimit = 400;

    public static string CacheDir => Path.Combine(Paths.Root, "launcher_tools", "covers");

    /// <summary>
    /// 取一张远程图片（异步、带缓存）。decodeWidth 是解码宽度，按显示尺寸给，别解原图。
    /// 失败返回 null，调用方自己决定显示占位符。
    /// </summary>
    public static async Task<ImageSource?> GetAsync(string url, int decodeWidth, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        lock (Gate)
        {
            if (Memo.TryGetValue(url, out var cached)) return cached;
        }

        var bytes = await GetBytesAsync(url, ct).ConfigureAwait(false);
        if (bytes == null || bytes.Length == 0) return null;

        // 解码放到线程池：DecodePixelWidth 让 WIC 只解出需要的大小
        var image = await Task.Run(() => Decode(bytes, decodeWidth), ct).ConfigureAwait(false);
        if (image == null) return null;

        lock (Gate)
        {
            if (Memo.Count >= MemoLimit) Memo.Clear();
            Memo[url] = image;
        }
        return image;
    }

    private static Task<byte[]?> GetBytesAsync(string url, CancellationToken ct)
    {
        lock (Gate)
        {
            // 同一张图可能被多个控件同时要（卡片 + 详情），只发一次请求
            if (Pending.TryGetValue(url, out var running)) return running;
            var task = LoadBytesAsync(url, ct);
            Pending[url] = task;
            return task;
        }
    }

    private static async Task<byte[]?> LoadBytesAsync(string url, CancellationToken ct)
    {
        try
        {
            var path = CachePath(url);
            if (File.Exists(path))
            {
                try
                {
                    var local = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
                    if (local.Length > 0) return local;
                }
                catch (Exception ex) { Log.Write($"读取图片缓存失败 {path}: {ex.Message}"); }
            }

            var bytes = await Http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(CacheDir);
                await File.WriteAllBytesAsync(path, bytes, ct).ConfigureAwait(false);
                TrimDiskCache();
            }
            catch (Exception ex) { Log.Write($"写图片缓存失败 {path}: {ex.Message}"); }
            return bytes;
        }
        catch (Exception ex)
        {
            Log.Write($"下载图片失败 {url}: {ex.Message}");
            return null;
        }
        finally
        {
            lock (Gate) Pending.Remove(url);
        }
    }

    private static ImageSource? Decode(byte[] bytes, int decodeWidth)
    {
        try
        {
            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = ms;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.EndInit();
            bmp.Freeze();               // 冻结后可以安全地跨线程交给 UI
            return bmp;
        }
        catch (Exception ex)
        {
            Log.Write($"解码图片失败: {ex.Message}");
            return null;
        }
    }

    /// <summary>URL → 缓存文件名（SHA1，避免特殊字符和重名）。</summary>
    internal static string CachePath(string url)
    {
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(url));
        return Path.Combine(CacheDir, Convert.ToHexString(hash).ToLowerInvariant() + ".img");
    }

    /// <summary>缓存目录超过上限就按最后写入时间删最旧的，防止越用越大。</summary>
    private static void TrimDiskCache()
    {
        try
        {
            var files = new DirectoryInfo(CacheDir).GetFiles("*.img");
            if (files.Length <= DiskLimit) return;
            foreach (var f in files.OrderBy(x => x.LastWriteTimeUtc).Take(files.Length - DiskLimit))
            {
                try { f.Delete(); } catch { /* 被占用就下次再删 */ }
            }
        }
        catch (Exception ex) { Log.Write("清理图片缓存失败: " + ex.Message); }
    }
}
