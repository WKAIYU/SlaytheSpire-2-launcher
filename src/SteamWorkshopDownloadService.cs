using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Sts2Launcher.Models;

namespace Sts2Launcher.Services;

/// <summary>
/// 尖塔补给站（Steam 创意工坊镜像）的 Mod 直下服务。
/// 协议逆向自 Workshop Vault Direct Downloader 脚本，全部在本机 C# 完成，无需浏览器扩展：
///   1) descriptor：站点 API 给 manifestId / depotId / depotKey / requestCode / CDN endpoints
///   2) token：第三方 CDN 用站点 API 换取带 token 的 query
///   3) manifest：CDN 下载 → zip 包 → 解压出二进制分段(magic+protobuf) → 文件清单
///   4) chunk：CDN 下载 → AES-256(ECB解IV + CBC解密) → VSZa 容器 → zstd 压缩体 → 7z 解压 → Adler32 校验
///   5) 打包：按 manifest 的文件路径组装成 zip，交给 ImportService 安装
/// 仅依赖内置 7z.exe 做 zstd 解压；无第三方 NuGet 包。
/// </summary>
public static class SteamWorkshopDownloadService
{
    private const string SiteBase = "https://workshop.apricityx.top";
    private const int AppId = 2868840;

    /// <summary>站点接口（JSON）专用：10 秒超时。站点后端挂掉时尽快失败，不让用户干等。</summary>
    private static readonly HttpClient Api = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>文件下载专用（manifest / chunk）：不限总时长，靠 CancellationToken 控制。</summary>
    private static readonly HttpClient Files = new() { Timeout = Timeout.InfiniteTimeSpan };

    private const string UA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    /// <summary>最近一次「站点接口不可用」的时间与原因；冷却期内直接失败，不再等超时。</summary>
    private static DateTime _siteDownAt = DateTime.MinValue;
    private static string _siteDownReason = "";
    private static readonly TimeSpan SiteDownCooldown = TimeSpan.FromMinutes(3);

    public sealed class Result
    {
        public bool Ok { get; set; }
        public string FilePath { get; set; } = "";
        public string Message { get; set; } = "";

        /// <summary>失败原因是站点后端不可用（而非条目问题），UI 可据此给出「稍后重试」的提示。</summary>
        public bool SiteDown { get; set; }
    }

    /// <summary>站点后端不可用（超时 / 5xx / 524）。与用户网络无关，单独区分以便给出准确提示。</summary>
    private sealed class SiteUnavailableException : Exception
    {
        public SiteUnavailableException(string message) : base(message) { }
    }

    // ----- descriptor / token -----
    private sealed class Descriptor
    {
        public string Mode = "", ManifestId = "", DepotId = "", RequestCode = "";
        public string DepotKeyBase64 = "", FileName = "", Title = "";
        public byte[] Key => string.IsNullOrEmpty(DepotKeyBase64) ? Array.Empty<byte>() : Convert.FromBase64String(DepotKeyBase64);
        public List<(string Origin, string Query)> Endpoints = new();
        public string QueryParams => $"appId={AppId}&publishedFileId={PublishedFileId}" +
            (string.IsNullOrEmpty(VersionId) ? "" : $"&versionId={Uri.EscapeDataString(VersionId)}") +
            (string.IsNullOrEmpty(GameBranch) ? "" : $"&gameBranch={Uri.EscapeDataString(GameBranch)}");
        public string PublishedFileId = "", VersionId = "", GameBranch = "";
    }

    private static async Task<Descriptor> FetchDescriptor(string publishedFileId, CancellationToken ct)
    {
        string url = $"{SiteBase}/api/downloads/browser/descriptor?appId={AppId}&publishedFileId={publishedFileId}";
        using var doc = JsonDocument.Parse(await Get(url, ct));
        var r = doc.RootElement;
        var d = new Descriptor
        {
            PublishedFileId = publishedFileId,
            Mode = Str(r, "mode"), ManifestId = Str(r, "manifestId"), DepotId = Str(r, "depotId"),
            RequestCode = Str(r, "requestCode"), DepotKeyBase64 = Str(r, "depotKeyBase64"),
            FileName = Str(r, "fileName"), Title = Str(r, "title"),
            VersionId = Str(r, "versionId"), GameBranch = Str(r, "gameBranch")
        };
        if (r.TryGetProperty("endpoints", out var eps) && eps.ValueKind == JsonValueKind.Array)
            foreach (var e in eps.EnumerateArray())
                d.Endpoints.Add((Str(e, "origin"), Str(e, "query")));
        return d;
    }

    private static async Task<(string Origin, string Query)> MintToken(Descriptor d, string origin, CancellationToken ct)
    {
        string host = new Uri(origin).Host;
        string url = $"{SiteBase}/api/downloads/browser/cdn/token?{d.QueryParams}&host={Uri.EscapeDataString(host)}";
        using var doc = JsonDocument.Parse(await Get(url, ct));
        return (Str(doc.RootElement, "origin"), Str(doc.RootElement, "query"));
    }

    /// <summary>
    /// 调站点 JSON 接口。失败分三类，调用方据此给不同提示：
    /// · 超时 / 5xx / 524 → SiteUnavailableException（站点后端不可用）
    /// · 4xx 且响应体带 message → InvalidOperationException（条目已下架、参数无效等）
    /// · 用户取消 → OperationCanceledException 原样抛出
    /// </summary>
    private static async Task<string> Get(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd(UA);
        req.Headers.Accept.ParseAdd("application/json");

        HttpResponseMessage resp;
        try
        {
            resp = await Api.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SiteUnavailableException(
                $"尖塔补给站接口 {Api.Timeout.TotalSeconds:0} 秒无响应（站点后端不可用）");
        }
        catch (HttpRequestException ex)
        {
            throw new SiteUnavailableException("连不上尖塔补给站：" + ex.Message);
        }

        using (resp)
        {
            int code = (int)resp.StatusCode;
            if (code >= 500 || code == 429)
            {
                // 524 是 Cloudflare 在源站 30 秒不响应时返回的，等于「站点后端卡死」
                throw new SiteUnavailableException(
                    $"尖塔补给站接口返回 {code}（站点后端不可用）");
            }
            if (!resp.IsSuccessStatusCode)
            {
                string body = "";
                try { body = await resp.Content.ReadAsStringAsync(ct); } catch { }
                string msg = ReadErrorMessage(body);
                throw new InvalidOperationException(
                    string.IsNullOrWhiteSpace(msg) ? $"站点接口返回 {code}" : msg);
            }
            return await resp.Content.ReadAsStringAsync(ct);
        }
    }

    /// <summary>取站点错误响应里的 message（{"code":"...","message":"..."}）。</summary>
    private static string ReadErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        try
        {
            using var doc = JsonDocument.Parse(body);
            return Str(doc.RootElement, "message");
        }
        catch { return ""; }
    }

    /// <summary>
    /// 先读条目状态，把「条目已被下架 / 被站点屏蔽」这类原因说清楚，
    /// 避免所有失败都表现成「超时」。
    /// </summary>
    private static async Task CheckAvailability(string publishedFileId, CancellationToken ct)
    {
        string url = $"{SiteBase}/api/workshop/item?appId={AppId}&publishedFileId={publishedFileId}";
        using var doc = JsonDocument.Parse(await Get(url, ct));
        string av = Str(doc.RootElement, "availability");
        if (av == "NOT_FOUND")
            throw new InvalidOperationException("站点没有收录这个条目（可能已从创意工坊删除）");
        if (av == "BLOCKED")
            throw new InvalidOperationException("这个条目已被站点下架，无法下载");
    }

    private static async Task<byte[]> GetBytes(string url, CancellationToken ct, IProgress<string>? progress = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.UserAgent.ParseAdd(UA);
        using var resp = await Files.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long total = resp.Content.Headers.ContentLength ?? 0;
        await using var src = await resp.Content.ReadAsStreamAsync(ct);
        await using var ms = new MemoryStream();
        var buf = new byte[81920];
        long read = 0; int n;
        while ((n = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
        {
            await ms.WriteAsync(buf.AsMemory(0, n), ct);
            read += n;
            if (total > 0 && read % (1024 * 1024) < buf.Length)
                progress?.Report($"下载中 {read / 1024 / 1024}/{total / 1024 / 1024} MB…");
        }
        return ms.ToArray();
    }

    // ----- manifest -----
    private sealed class ManifestFile
    {
        public string Path = "";
        public long Size;
        public byte[] Sha = Array.Empty<byte>();
        public bool Link;
        public string LinkTarget = "";
        public List<ManifestChunk> Chunks = new();
    }
    private sealed class ManifestChunk
    {
        public byte[] Sha = Array.Empty<byte>();
        public uint Crc;
        public long Offset;
        public int OriginalLength;
    }

    private static async Task<List<ManifestFile>> FetchManifest(
        Descriptor d, IProgress<string>? progress, CancellationToken ct)
    {
        // 选第一个 CDN，需要 token 就换一个
        var ep = d.Endpoints.FirstOrDefault();
        if (ep.Origin == "") throw new InvalidOperationException("站点未返回可用的 Steam CDN 节点");
        string query = ep.Query;
        if (string.IsNullOrEmpty(query) && IsThirdParty(ep.Origin))
        {
            var minted = await MintToken(d, ep.Origin, ct);
            ep = minted; query = minted.Query;
        }
        string rc = d.RequestCode != "0" ? "/" + d.RequestCode : "";
        string url = $"{ep.Origin}/depot/{d.DepotId}/manifest/{d.ManifestId}/5{rc}" +
            (string.IsNullOrEmpty(query) ? "" : "?" + query.TrimStart('?'));
        progress?.Report("读取 Steam 文件清单…");
        byte[] zip = await GetBytes(url, ct);
        byte[] payload;
        using (var z = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
        {
            var first = z.Entries.FirstOrDefault() ?? throw new InvalidOperationException("manifest 压缩包为空");
            using var es = first.Open();
            using var ms = new MemoryStream(); es.CopyTo(ms); payload = ms.ToArray();
        }
        return ParseManifest(payload, d);
    }

    private static bool IsThirdParty(string origin)
    {
        try { return !new Uri(origin).Host.EndsWith(".steamcontent.com", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    private const uint MAGIC_PAYLOAD = 1911953360;   // 0x71F67BD0
    private const uint MAGIC_METADATA = 524817086;   // 0x1F42335E
    private const uint MAGIC_END = 851711403;

    private static List<ManifestFile> ParseManifest(byte[] data, Descriptor d)
    {
        byte[]? payload = null, metadata = null;
        int off = 0;
        while (off + 8 <= data.Length)
        {
            uint magic = BitConverter.ToUInt32(data, off); off += 4;
            if (magic == MAGIC_END) break;
            if (off + 4 > data.Length) break;
            int len = (int)BitConverter.ToUInt32(data, off); off += 4;
            if (off + len > data.Length) break;
            var sec = new byte[len]; Array.Copy(data, off, sec, 0, len); off += len;
            if (magic == MAGIC_PAYLOAD) payload = sec;
            else if (magic == MAGIC_METADATA) metadata = sec;
        }
        if (payload == null || metadata == null) throw new InvalidOperationException("Steam manifest 分段不完整");

        bool namesEncrypted = false;
        var mr = new ProtoReader(metadata, "metadata");
        while (!mr.Done)
        {
            var (field, wire) = mr.Tag();
            if (field == 4 && wire == 0) namesEncrypted = mr.Varint() != 0;
            else mr.Skip(wire);
        }

        var files = new List<ManifestFile>();
        var pr = new ProtoReader(payload, "payload");
        while (!pr.Done)
        {
            var (field, wire) = pr.Tag();
            if (field == 1 && wire == 2) files.Add(ParseFile(pr.Bytes(), namesEncrypted ? d.Key : null));
            else pr.Skip(wire);
        }
        return files;
    }

    private static ManifestFile ParseFile(byte[] data, byte[]? nameKey)
    {
        var f = new ManifestFile();
        var r = new ProtoReader(data, "file");
        string nameB64 = "";
        while (!r.Done)
        {
            var (field, wire) = r.Tag();
            if (field == 1 && wire == 2) nameB64 = Encoding.UTF8.GetString(r.Bytes());
            else if (field == 2 && wire == 0) f.Size = (long)r.Varint();
            else if (field == 4 && wire == 2) r.Bytes();          // 忽略：额外元数据
            else if (field == 5 && wire == 2) f.Sha = r.Bytes();  // shaContent
            else if (field == 6 && wire == 2) f.Chunks.Add(ParseChunk(r.Bytes()));
            else if (field == 7 && wire == 2) f.LinkTarget = Encoding.UTF8.GetString(r.Bytes()).Replace('\\', '/').Trim();
            else r.Skip(wire);                                    // field 3 等：varint，直接跳过
        }
        nameB64 = nameB64.Replace(" ", "").Replace("\n", "").Replace("\r", "").Trim();
        if (nameKey != null)
        {
            try
            {
                var enc = Convert.FromBase64String(nameB64);
                f.Path = enc.Length > 0 ? DecryptName(enc, nameKey) : nameB64;
            }
            catch { f.Path = nameB64; }
        }
        else f.Path = nameB64;
        f.Path = f.Path.Replace('\\', '/').Trim();
        f.Link = !string.IsNullOrEmpty(f.LinkTarget);
        return f;
    }

    private static ManifestChunk ParseChunk(byte[] data)
    {
        var c = new ManifestChunk();
        var r = new ProtoReader(data, "chunk");
        while (!r.Done)
        {
            var (field, wire) = r.Tag();
            switch (field)
            {
                case 1 when wire == 2: c.Sha = r.Bytes(); break;
                case 2 when wire == 5: c.Crc = r.Fixed32(); break;
                case 3 when wire == 0: c.Offset = (long)r.Varint(); break;
                case 4 when wire == 0: c.OriginalLength = (int)r.Varint(); break;
                default: r.Skip(wire); break;
            }
        }
        return c;
    }

    /// <summary>protobuf 读取器（ Steam manifest 用的 varint / bytes / fixed32 ）。</summary>
    private sealed class ProtoReader
    {
        private readonly byte[] _b; private int _o;
        private readonly string _label;
        public int Offset => _o;
        public ProtoReader(byte[] b, string label = "?") { _b = b; _label = label; }
        public bool Done => _o >= _b.Length;
        public (int Field, int Wire) Tag() { var v = Varint(); return ((int)(v >> 3), (int)(v & 7)); }
        public ulong Varint()
        {
            ulong r = 0; int shift = 0;
            while (_o < _b.Length)
            {
                byte x = _b[_o++]; r |= (ulong)(x & 0x7F) << shift;
                if ((x & 0x80) == 0) return r;
                shift += 7; if (shift > 63) throw new InvalidDataException("manifest varint 过长");
            }
            throw new InvalidDataException("manifest varint 截断");
        }
        public byte[] Bytes()
        {
            int len = (int)Varint();
            if (len < 0 || _o + len > _b.Length) throw new InvalidDataException("manifest bytes 截断");
            var v = new byte[len]; Array.Copy(_b, _o, v, 0, len); _o += len; return v;
        }
        public uint Fixed32()
        {
            if (_o + 4 > _b.Length) throw new InvalidDataException("manifest fixed32 截断");
            uint v = BitConverter.ToUInt32(_b, _o); _o += 4; return v;
        }
        public void Skip(int wire)
        {
            if (wire == 0) Varint();
            else if (wire == 1) _o += 8;
            else if (wire == 2) _o += (int)Varint();
            else if (wire == 5) _o += 4;
            else throw new InvalidDataException($"不支持的 manifest wire type {wire} ({_label} offset={_o})");
            if (_o > _b.Length) throw new InvalidDataException("manifest 字段截断");
        }
    }

    // ----- 解密 / 解压 -----
    private static byte[] AesEcbDecrypt(byte[] key, byte[] block)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None;
        using var dec = aes.CreateDecryptor(key, new byte[16]);
        return dec.TransformFinalBlock(block, 0, block.Length);
    }
    private static byte[] AesCbcDecrypt(byte[] key, byte[] iv, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.None;
        using var dec = aes.CreateDecryptor(key, iv);
        return dec.TransformFinalBlock(data, 0, data.Length);
    }
    private static byte[] DecryptChunk(byte[] raw, byte[] key)
    {
        if (key.Length != 32 || raw.Length <= 16) throw new InvalidDataException("depot key 或 chunk 无效");
        byte[] iv = AesEcbDecrypt(key, raw[..16]);
        return AesCbcDecrypt(key, iv, raw[16..]);
    }
    private static string DecryptName(byte[] encrypted, byte[] key)
    {
        if (encrypted.Length <= 16) throw new InvalidDataException("加密文件名截断");
        byte[] iv = AesEcbDecrypt(key, encrypted[..16]);
        byte[] body = encrypted[16..];
        // 脚本的 cbc.decrypt 默认走 PKCS7 去填充；同时兼容尾部 \0 填充
        byte[] clear;
        try { clear = AesCbcDecryptPkcs7(key, iv, body); }
        catch { clear = AesCbcDecrypt(key, iv, body); }
        int end = clear.Length; while (end > 0 && clear[end - 1] == 0) end--;
        return Encoding.UTF8.GetString(clear, 0, end).Replace('\\', '/').Trim();
    }

    private static byte[] AesCbcDecryptPkcs7(byte[] key, byte[] iv, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Mode = CipherMode.CBC; aes.Padding = PaddingMode.PKCS7;
        using var dec = aes.CreateDecryptor(key, iv);
        return dec.TransformFinalBlock(data, 0, data.Length);
    }

    private static uint SteamAdler32(byte[] data)
    {
        uint a = 0, b = 0;
        foreach (byte v in data) { a = (a + v) % 65521; b = (b + a) % 65521; }
        return (b << 16) | a;
    }

    /// <summary>VSZa 容器：8 字节头 + zstd 数据 + 15 字节尾；用内置 7z 解 zstd。</summary>
    private static byte[] DecompressChunk(byte[] clear, int expectedSize)
    {
        // VSZa / VZa / zip / 裸数据
        if (clear.Length >= 4 && clear[0] == 'P' && clear[1] == 'K' && clear[2] == 3 && clear[3] == 4)
            return FirstZipEntry(clear);
        int headLen = (clear.Length >= 4 && clear[0] == 'V' && clear[1] == 'S' && clear[2] == 'Z' && clear[3] == 'a') ? 8
                    : (clear.Length >= 3 && clear[0] == 'V' && clear[1] == 'Z' && clear[2] == 'a') ? 0 : -1;
        if (headLen < 0) return clear.Length == expectedSize ? clear : throw new InvalidDataException("不支持的 Steam chunk 格式");
        int tail = headLen == 8 ? 15 : 10;
        if (clear.Length <= headLen + tail) throw new InvalidDataException("Steam chunk 容器截断");
        byte[] body = clear[headLen..(clear.Length - tail)];
        if (body.Length >= 4 && body[0] == 0x28 && body[1] == 0xB5 && body[2] == 0x2F && body[3] == 0xFD)
            return ZstdVia7z(body, expectedSize);
        // VZip(LZMA) 等其它格式本服务不支持，明确报错
        throw new InvalidDataException("Steam chunk 使用了本服务不支持的压缩格式");
    }

    private static byte[] FirstZipEntry(byte[] zipBytes)
    {
        using var z = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var e = z.Entries.FirstOrDefault() ?? throw new InvalidDataException("zip 为空");
        using var s = e.Open(); using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
    }

    private static byte[] ZstdVia7z(byte[] body, int expectedSize)
    {
        string tmp = Path.Combine(Path.GetTempPath(), "sts2_zstd_" + Guid.NewGuid().ToString("N"));
        string inFile = tmp + ".zst", outDir = tmp + "_out";
        try
        {
            File.WriteAllBytes(inFile, body);
            Directory.CreateDirectory(outDir);
            var psi = new ProcessStartInfo(Paths.SevenZipExe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            };
            psi.ArgumentList.Add("e"); psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add(inFile); psi.ArgumentList.Add("-o" + outDir);
            using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 7z.exe");
            string stdout = proc.StandardOutput.ReadToEnd(); string stderr = proc.StandardError.ReadToEnd();
            proc.WaitForExit();
            var outFile = Directory.GetFiles(outDir).FirstOrDefault();
            if (outFile == null) throw new InvalidOperationException("7z zstd 解压失败：" + (stderr + stdout).Trim());
            var result = File.ReadAllBytes(outFile);
            if (result.Length != expectedSize)
                throw new InvalidDataException($"chunk 解压大小不符：{result.Length} != {expectedSize}");
            return result;
        }
        finally
        {
            try { if (File.Exists(inFile)) File.Delete(inFile); } catch { }
            try { if (Directory.Exists(outDir)) Directory.Delete(outDir, true); } catch { }
        }
    }

    /// <summary>
    /// 探一次下载接口能不能用（线路自检用）：只取 descriptor，不下载任何文件。
    /// force=false 时若站点刚被判定不可用，直接复用结论、不再发请求。
    /// 探测结论与真实下载共用同一份「站点不可用」记忆，所以自检发现挂了之后，
    /// 点下载会立刻失败而不是再等 10 秒。
    /// </summary>
    public static async Task<(bool Ok, string Message)> ProbeDownloadAsync(
        string publishedFileId, bool force, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(publishedFileId))
            return (false, "站点没有返回可探测的条目");

        if (!force && DateTime.Now - _siteDownAt < SiteDownCooldown)
            return (false, _siteDownReason);

        try
        {
            var d = await FetchDescriptor(publishedFileId, ct);
            if (d.Mode != "UGC") return (false, "站点返回的条目不是 UGC 模式");
            _siteDownAt = DateTime.MinValue;
            return (true, "");
        }
        catch (SiteUnavailableException ex)
        {
            _siteDownAt = DateTime.Now;
            _siteDownReason = ex.Message;
            return (false, ex.Message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            _siteDownAt = DateTime.Now;
            _siteDownReason = $"尖塔补给站接口 {Api.Timeout.TotalSeconds:0} 秒无响应（站点后端不可用）";
            return (false, _siteDownReason);
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    // ----- 主流程 -----
    public static async Task<Result> DownloadAsync(
        string publishedFileId, string displayName, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        try
        {
            if (!File.Exists(Paths.SevenZipExe))
                return new Result { Message = "找不到 launcher_tools\\7z.exe，无法解压 Steam chunk" };

            // 站点后端刚挂过：冷却期内直接说明情况，不再让用户每次白等 10 秒。
            if (DateTime.Now - _siteDownAt < SiteDownCooldown)
                return SiteDownResult(_siteDownReason, cached: true);

            progress?.Report("检查条目状态…");
            await CheckAvailability(publishedFileId, ct);

            progress?.Report("读取 Steam 下载描述…");
            var d = await FetchDescriptor(publishedFileId, ct);
            if (d.Mode != "UGC") return new Result { Message = "该条目不是 UGC 模式，无法用 Steam 协议下载" };
            var files = await FetchManifest(d, progress, ct);
            _siteDownAt = DateTime.MinValue;   // 成功一次就清掉「站点不可用」记忆

            // 检测共同的顶层文件夹（Steam 条目常见「ModName/xxx」结构），打包时去掉它，
            // 否则 ImportService 会把整层带进 mods，形成 mods/名字/ModName/xxx 的嵌套。
            string commonTop = "";
            var realFiles = files.Where(f => !f.Link && f.Size > 0).ToList();
            if (realFiles.Count > 0)
            {
                var firstTop = realFiles[0].Path.Split('/')[0];
                if (!string.IsNullOrEmpty(firstTop) && realFiles.All(f => f.Path.Split('/')[0] == firstTop))
                    commonTop = firstTop + "/";
            }

            // 逐文件下载 chunk、解密、校验，写入临时目录
            string workDir = Path.Combine(Path.GetTempPath(), "sts2_workshop_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(workDir);
            try
            {
                int done = 0, total = realFiles.Count;
                foreach (var f in realFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    string rel = f.Path.StartsWith(commonTop, StringComparison.OrdinalIgnoreCase)
                        ? f.Path[commonTop.Length..] : f.Path;
                    string safeRel = string.Join("/", rel.Split('/').Select(p => Sanitize(p)));
                    string dest = Path.Combine(workDir, safeRel.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    using var fs = new FileStream(dest, FileMode.Create, FileAccess.Write);
                    foreach (var c in f.Chunks.OrderBy(c => c.Offset))
                    {
                        string hex = Convert.ToHexString(c.Sha).ToLowerInvariant();
                        string ep = d.Endpoints.FirstOrDefault().Origin;
                        string query = d.Endpoints.FirstOrDefault().Query;
                        if (string.IsNullOrEmpty(query) && IsThirdParty(ep))
                            query = (await MintToken(d, ep, ct)).Query;
                        string curl = $"{ep}/depot/{d.DepotId}/chunk/{hex}" +
                            (string.IsNullOrEmpty(query) ? "" : "?" + query.TrimStart('?'));
                        byte[] raw = await GetBytes(curl, ct);
                        byte[] clear = DecryptChunk(raw, d.Key);
                        byte[] data = DecompressChunk(clear, c.OriginalLength);
                        if (data.Length != c.OriginalLength)
                            throw new InvalidDataException($"chunk 长度不符：{data.Length} != {c.OriginalLength}");
                        if (SteamAdler32(data) != c.Crc)
                            throw new InvalidDataException("chunk Adler32 校验失败");
                        await fs.WriteAsync(data, ct);
                    }
                    progress?.Report($"已处理 {++done}/{total} 个文件");
                }

                // 用内置 7z 打包整个目录为 zip，交给 ImportService 安装。
                // 用 Mod 名命名：ImportService.SuggestName 取 zip 文件名作为安装目录名。
                string safeName = new string((displayName ?? "workshop").Select(c =>
                    Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
                if (string.IsNullOrWhiteSpace(safeName)) safeName = "workshop";
                string zipPath = Path.Combine(Path.GetTempPath(),
                    safeName + "_" + Guid.NewGuid().ToString("N")[..6] + ".zip");
                var psi = new ProcessStartInfo(Paths.SevenZipExe)
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                };
                psi.ArgumentList.Add("a"); psi.ArgumentList.Add("-tzip"); psi.ArgumentList.Add(zipPath);
                psi.ArgumentList.Add(workDir + Path.DirectorySeparatorChar + "*");
                using var proc = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 7z.exe 打包");
                proc.StandardOutput.ReadToEnd(); proc.StandardError.ReadToEnd(); proc.WaitForExit();
                if (!File.Exists(zipPath)) throw new InvalidOperationException("7z 打包 zip 失败");
                return new Result { Ok = true, FilePath = zipPath, Message = "已下载并打包完成" };
            }
            finally
            {
                try { Directory.Delete(workDir, true); } catch { }
            }
        }
        // 用户主动取消：只有 ct 真的被取消才算，超时（HttpClient 的 TaskCanceledException）
        // 必须走下面两条分支，否则会被误报成「已取消下载」。
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Log.Write($"Steam Workshop 下载已取消: {publishedFileId} {displayName}");
            return new Result { Message = "已取消下载" };
        }
        catch (SiteUnavailableException ex)
        {
            _siteDownAt = DateTime.Now;
            _siteDownReason = ex.Message;
            Log.Write($"尖塔补给站下载失败（站点不可用）: {publishedFileId} {displayName} → {ex.Message}");
            return SiteDownResult(ex.Message, cached: false);
        }
        catch (Exception ex)
        {
            Log.Write($"Steam Workshop 下载失败: {publishedFileId} {displayName} → {ex}");
            return new Result { Message = "下载失败：" + ex.Message };
        }
    }

    /// <summary>站点后端不可用时的统一结果：说清是站点的问题，并给下一步。</summary>
    private static Result SiteDownResult(string reason, bool cached)
    {
        string when = cached
            ? $"（{_siteDownAt:HH:mm:ss} 检测到的，3 分钟内不再重试）"
            : "";
        return new Result
        {
            SiteDown = true,
            Message = $"{reason}{when}。这条线路现在对所有用户都不通，" +
                      "不是你的网络或 Mod 的问题；可稍后重试，或点「在原站查看」用浏览器扩展下载。"
        };
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return s.Trim() is "" or "." or ".." ? "_" : s;
    }

    private static string Str(JsonElement o, string key)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(key, out var v)) return "";
        return v.ValueKind switch
        {
            JsonValueKind.String => v.GetString() ?? "",
            JsonValueKind.Number => v.GetRawText(),   // requestCode / manifestId 等站点返回的是数字
            _ => ""
        };
    }
}
