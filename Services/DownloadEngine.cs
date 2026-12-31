using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using FufengNext.Models;
using Microsoft.Win32.SafeHandles;

namespace FufengNext.Services;

public sealed class FatalDownloadException : Exception { public FatalDownloadException(string m) : base(m) { } }
public sealed class TransientDownloadException : Exception { public TransientDownloadException(string m) : base(m) { } }
public sealed class HttpStatusException : Exception
{
    public int StatusCode { get; }
    public HttpStatusException(int code) : base("HTTP " + code) { StatusCode = code; }
    public bool Transient => StatusCode == 408 || StatusCode == 429 || StatusCode >= 500;
}

public static class DownloadErrors
{
    public static string Describe(Exception ex)
    {
        if (ex is FatalDownloadException) return ex.Message;
        if (ex is TransientDownloadException) return ex.Message;
        if (ex is HttpStatusException h) return h.StatusCode switch
        {
            401 or 403 => "没有下载权限，链接可能需要登录或已经过期。",
            404 or 410 => "服务器找不到这个文件，可能已被移除或链接已失效。",
            416 => "服务器无法从已保存的位置继续传输，可以重试或更换链接。",
            429 => "服务器收到的请求过多，请稍后再试。",
            >= 500 => "服务器暂时无法提供这个文件，请稍后再试。",
            _ => $"服务器返回了异常状态，暂时无法下载。（状态 {h.StatusCode}）"
        };
        if (ex is UnauthorizedAccessException) return "没有权限写入下载目录。请在设置中更换位置，或检查文件夹权限。";
        if (ex is DirectoryNotFoundException) return "下载目录不存在，也无法自动创建。请更换保存位置。";
        if (ex is PathTooLongException) return "文件名或保存路径太长，请缩短文件名或更换下载目录。";
        if (ex is IOException io)
        {
            var hr = io.HResult & 0xFFFF;
            if (hr is 0x70 or 0x27 or 0x6F) return "磁盘空间不足或设备无法写入，请清理空间后重试。";
            if (io.InnerException is SocketException || io.Message.Contains("response ended prematurely", StringComparison.OrdinalIgnoreCase) || io.Message.Contains("response ended", StringComparison.OrdinalIgnoreCase)) return "网络连接中断，进度已保存，可以稍后继续。";
            return "读写下载文件时遇到问题，请检查磁盘空间、下载目录和设备状态。";
        }
        if (ex is SocketException || ex is HttpRequestException) return "无法连接下载服务器，请检查网络后重试。";
        if (ex is OperationCanceledException) return "连接服务器超时，请检查网络后重试。";
        if (ex is OutOfMemoryException) return "文件过大或可用内存不足，暂时无法继续。";
        return "下载时遇到意外情况，可以重试或更换链接。";
    }
    public static bool IsTransient(Exception ex)
    {
        if (ex is FatalDownloadException or UnauthorizedAccessException or DirectoryNotFoundException or PathTooLongException or OutOfMemoryException) return false;
        if (ex is TransientDownloadException) return true;
        if (ex is HttpStatusException h) return h.Transient;
        if (ex is IOException io) { var hr = io.HResult & 0xFFFF; if (hr is 0x70 or 0x27 or 0x6F) return false; }
        if (ex is FormatException or InvalidDataException) return false;
        return ex is HttpRequestException or SocketException or IOException or OperationCanceledException;
    }
}

public sealed class RateBucket
{
    readonly object _sync = new();
    double _allowance; long _last = Stopwatch.GetTimestamp();
    public TimeSpan Consume(long bytes, long bytesPerSecond)
    {
        if (bytesPerSecond <= 0) { lock (_sync) { _allowance = 0; _last = Stopwatch.GetTimestamp(); } return TimeSpan.Zero; }
        lock (_sync)
        {
            var now = Stopwatch.GetTimestamp(); var elapsed = (now - _last) / (double)Stopwatch.Frequency; _last = now;
            var cap = Math.Min(bytesPerSecond * 0.25, 262144);
            _allowance = Math.Min(cap, _allowance + elapsed * bytesPerSecond) - bytes;
            return _allowance < 0 ? TimeSpan.FromSeconds(-_allowance / bytesPerSecond) : TimeSpan.Zero;
        }
    }
}

public sealed class BandwidthGovernor
{
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, RateBucket> _buckets = new();
    public async ValueTask ThrottleAsync(string taskId, int bytes, long globalLimit, long taskLimit, CancellationToken ct)
    {
        TimeSpan wait = TimeSpan.Zero;
        if (globalLimit > 0) wait = _buckets.GetOrAdd("global", _ => new RateBucket()).Consume(bytes, globalLimit);
        if (taskLimit > 0) { var local = _buckets.GetOrAdd("task:" + taskId, _ => new RateBucket()).Consume(bytes, taskLimit); if (local > wait) wait = local; }
        if (wait > TimeSpan.Zero) { if (wait > TimeSpan.FromDays(1)) wait = TimeSpan.FromDays(1); await Task.Delay(wait, ct).ConfigureAwait(false); }
    }
}

public sealed class DownloadEngine
{
    readonly HttpClient _http;
    readonly BandwidthGovernor _governor;
    static readonly HashSet<string> HlsTypes = new(StringComparer.OrdinalIgnoreCase) { "application/vnd.apple.mpegurl", "application/x-mpegurl", "audio/mpegurl", "audio/x-mpegurl", "application/mpegurl" };
    static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);
    internal static async Task<HttpResponseMessage> SendIdleAsync(HttpClient http, HttpRequestMessage request, HttpCompletionOption option, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(IdleTimeout);
        try { return await http.SendAsync(request, option, idle.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TransientDownloadException("服务器长时间没有响应，连接已中止，稍后会继续尝试。"); }
    }
    internal static async Task<int> ReadIdleAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(IdleTimeout);
        try { return await stream.ReadAsync(buffer, idle.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TransientDownloadException("服务器长时间没有传来数据，连接已中止，稍后会继续尝试。"); }
    }
    static async Task<byte[]> ReadContentIdleAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        var buffer = new byte[65536];
        while (true) { int n = await ReadIdleAsync(stream, buffer, ct).ConfigureAwait(false); if (n <= 0) break; if (output.Length + n > 16 * 1024 * 1024) throw new FatalDownloadException("视频列表文件异常庞大，暂时无法解析。"); output.Write(buffer, 0, n); }
        return output.ToArray();
    }
    public DownloadEngine(BandwidthGovernor governor)
    {
        _governor = governor;
        var handler = new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.None, AllowAutoRedirect = true, MaxAutomaticRedirections = 10, ConnectTimeout = TimeSpan.FromSeconds(20), PooledConnectionLifetime = TimeSpan.FromMinutes(5), MaxConnectionsPerServer = 128, UseCookies = false };
        _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) FufengNext/" + AppPaths.VersionNumber);
        _http.DefaultRequestHeaders.Accept.ParseAdd("*/*");
    }
    HttpRequestMessage Request(DownloadTask t, HttpMethod method, string url)
    {
        var r = new HttpRequestMessage(method, url);
        r.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
        if (!string.IsNullOrEmpty(t.Referer)) r.Headers.TryAddWithoutValidation("Referer", t.Referer);
        if (!string.IsNullOrEmpty(t.Cookie)) r.Headers.TryAddWithoutValidation("Cookie", t.Cookie);
        if (!string.IsNullOrEmpty(t.UserAgent)) r.Headers.TryAddWithoutValidation("User-Agent", t.UserAgent);
        return r;
    }
    public async Task<string> RunAsync(DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Uri.TryCreate(task.Url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) throw new FatalDownloadException("这个下载链接格式不正确，请使用以 http 或 https 开头的链接。");
        Directory.CreateDirectory(task.SaveDirectory);
        var path = uri.AbsolutePath;
        if (task.Kind == DownloadKind.BitTorrent) throw new FatalDownloadException("种子任务使用了错误的下载方式，请重新添加。");
        if (path.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)) throw new FatalDownloadException("这是 DASH 视频流，目前不支持下载。");
        if (task.Kind == DownloadKind.Hls || path.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            task.Kind = DownloadKind.Hls;
            await DownloadHlsAsync(task, settings, ct).ConfigureAwait(false);
            return AppPaths.PartPath(task);
        }
        return await DownloadHttpAsync(task, settings, ct).ConfigureAwait(false);
    }

    async Task<string> DownloadHttpAsync(DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        long? probeTotal = null; bool supportsRange; string? etag = null, modified = null, cdName = null, mediaType = null, finalUrl = null;
        using (var probe = Request(task, HttpMethod.Get, task.Url))
        {
            probe.Headers.Range = new RangeHeaderValue(0, 0);
            using var resp = await SendIdleAsync(_http, probe, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new HttpStatusException((int)resp.StatusCode);
            mediaType = resp.Content.Headers.ContentType?.MediaType;
            if (mediaType != null && HlsTypes.Contains(mediaType)) { task.ContentType = mediaType; task.Kind = DownloadKind.Hls; return await DownloadHlsFromProbeAsync(task, settings, ct).ConfigureAwait(false); }
            if (string.Equals(mediaType, "application/dash+xml", StringComparison.OrdinalIgnoreCase)) throw new FatalDownloadException("这是 DASH 视频流，目前不支持下载。");
            if (resp.StatusCode == HttpStatusCode.PartialContent && resp.Content.Headers.ContentRange is { } cr) { probeTotal = cr.Length; supportsRange = cr.From == 0; }
            else { probeTotal = resp.Content.Headers.ContentLength; supportsRange = false; }
            etag = resp.Headers.ETag?.ToString(); modified = resp.Content.Headers.LastModified?.ToString("R");
            cdName = resp.Content.Headers.ContentDisposition?.FileNameStar ?? resp.Content.Headers.ContentDisposition?.FileName;
            finalUrl = resp.RequestMessage?.RequestUri?.AbsoluteUri;
            task.ContentType = mediaType;
        }
        ApplyHttpFileName(task, cdName, finalUrl ?? task.Url, mediaType);
        var oldTotal = task.TotalBytes; var oldEtag = task.ETag; var oldModified = task.LastModified;
        var hasProgress = task.Segments.Count > 0 || task.CompletedBytes > 0;
        var changed = hasProgress && ((oldTotal > 0 && probeTotal > 0 && oldTotal != probeTotal) || (oldEtag != null && oldEtag != etag) || (oldEtag == null && oldModified != null && oldModified != modified));
        if (changed) { task.ResetForRestart(); }
        task.SupportsRange = supportsRange; task.TotalBytes = probeTotal ?? 0; task.ETag = changed ? etag : (etag ?? oldEtag); task.LastModified = changed ? modified : (modified ?? oldModified); task.IfRange = task.ETag ?? task.LastModified; task.ContentType = mediaType;
        if (task.StartedAt == null) task.StartedAt = DateTime.Now;
        var part = AppPaths.PartPath(task);
        if (task.Segments.Count > 0 && !File.Exists(part)) { foreach (var s in task.Segments) s.Done = 0; task.CompletedBytes = 0; }
        if ((task.Segments.Count > 0 || task.CompletedBytes > 0) && task.CompletedBytes > 0 && task.TotalBytes > 0 && task.CompletedBytes >= task.TotalBytes)
        {
            if(File.Exists(part) && new FileInfo(part).Length == task.TotalBytes) { await MergeAudioIfNeededAsync(task, settings, part, ct).ConfigureAwait(false); return part; }
            if(task.Segments.Count > 0) { foreach(var s in task.Segments) s.Done = 0; } task.CompletedBytes = 0;
        }
        if (supportsRange && task.TotalBytes > 0)
        {
            await DownloadSegmentedAsync(task, settings, part, ct).ConfigureAwait(false);
        }
        else await DownloadSingleAsync(task, settings, part, supportsRange, ct).ConfigureAwait(false);
        await MergeAudioIfNeededAsync(task, settings, part, ct).ConfigureAwait(false);
        return part;
    }

    async Task MergeAudioIfNeededAsync(DownloadTask task, AppSettings settings, string videoPart, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(task.AudioUrl)) return;
        ct.ThrowIfCancellationRequested();
        string prefix = task.Id.Length >= 8 ? task.Id[..8] : task.Id.PadRight(8, '0');
        string audioId = "mux" + prefix[..5];
        var audioTask = new DownloadTask { Id = audioId, Url = task.AudioUrl, SaveDirectory = task.SaveDirectory, FileName = ".fufeng-audio-" + prefix[..6] + ".m4a", Kind = DownloadKind.Http, AutoFileName = false, Cookie = task.AudioCookie ?? task.Cookie, Referer = task.Referer, UserAgent = task.UserAgent, UseAutoCategory = false };
        string audioPart = AppPaths.PartPath(audioTask);
        string merged = Path.Combine(task.SaveDirectory, ".fufeng-mux-" + prefix + ".mp4");
        try
        {
            await DownloadHttpAsync(audioTask, settings, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(audioPart)) throw new IOException("下载完成但找不到音频临时文件。");
            await MediaMuxer.MuxAsync(videoPart, audioPart, merged, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            File.Move(merged, videoPart, true);
            string stem = Path.GetFileNameWithoutExtension(task.FileName);
            task.FileName = ByteText.FileSafe((string.IsNullOrWhiteSpace(stem) ? "视频" : stem) + ".mp4");
        }
        finally
        {
            try { if (File.Exists(audioPart)) File.Delete(audioPart); } catch { }
            try { if (File.Exists(merged)) File.Delete(merged); } catch { }
        }
    }

    async Task<string> DownloadHlsFromProbeAsync(DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        await DownloadHlsAsync(task, settings, ct).ConfigureAwait(false);
        return AppPaths.PartPath(task);
    }

    static void ApplyHttpFileName(DownloadTask task, string? dispositionName, string url, string? mediaType)
    {
        string serverName = RemoteFileName(dispositionName);
        string urlName = FileNameFromUrl(url);
        string current = task.FileName ?? "";
        bool manual = !task.AutoFileName && !task.FromBrowser && !IsPlaceholderName(current);
        string chosen = "";
        if (manual) chosen = current;
        else if (serverName.Length > 0 && !IsPlaceholderName(serverName)) chosen = serverName;
        else if (urlName.Length > 0 && !IsPlaceholderName(urlName)) chosen = urlName;
        else if (serverName.Length > 0) chosen = serverName;
        else if (urlName.Length > 0) chosen = urlName;
        else chosen = current;
        if (chosen.Length > 0) task.FileName = ByteText.FileSafe(chosen);
        if (string.IsNullOrEmpty(Path.GetExtension(task.FileName)))
        {
            string inferred = FileKinds.ExtensionForContentType(mediaType);
            if (inferred.Length == 0 && urlName.Length > 0) { string fromUrl = Path.GetExtension(urlName); if (fromUrl.Length is > 1 and <= 16) inferred = fromUrl; }
            if (inferred.Length > 0) task.FileName = ByteText.FileSafe(task.FileName + inferred);
        }
        task.AutoFileName = false;
    }
    static bool IsPlaceholderName(string? name)
    {
        string stem = Path.GetFileNameWithoutExtension((name ?? "").Trim()).Trim();
        return stem.Length == 0 || stem is "下载任务" or "下载文件" or "下载的文件" or "文件" or "未命名文件" or "下载" or "download" or "file";
    }
    static string RemoteFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string s = raw.Trim(); if (s.Length >= 2 && s[0] == '"' && s[^1] == '"') s = s[1..^1];
        s = s.Replace("\\\"", "\"").Replace("\\\\", "\\");
        try { s = Uri.UnescapeDataString(s); } catch { }
        s = s.Replace('\\', '/'); s = s[(s.LastIndexOf('/') + 1)..].Trim().TrimEnd('.', ' ');
        return s.Length == 0 ? "" : ByteText.FileSafe(s);
    }
    static string FileNameFromUrl(string url)
    {
        try
        {
            var u = new Uri(url);
            string name = Uri.UnescapeDataString(Path.GetFileName(u.AbsolutePath));
            if (string.IsNullOrWhiteSpace(name)) return "";
            return ByteText.FileSafe(name);
        }
        catch { return ""; }
    }

    async Task DownloadSegmentedAsync(DownloadTask task, AppSettings settings, string part, CancellationToken ct)
    {
        if (task.Segments.Count == 0)
        {
            int n = Math.Clamp(settings.MaxConnectionsPerTask, 1, 64);
            if (task.TotalBytes < 2 * 1024 * 1024) n = 1;
            n = (int)Math.Min(n, Math.Max(1, task.TotalBytes));
            long chunk = task.TotalBytes / n; long pos = 0;
            for (int i = 0; i < n; i++) { long end = i == n - 1 ? task.TotalBytes : pos + chunk; task.Segments.Add(new SegmentProgress { Start = pos, End = end, Done = 0 }); pos = end; }
            task.CompletedBytes = 0;
        }
        CheckSpace(task, part);
        using var handle = File.OpenHandle(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous | FileOptions.RandomAccess);
        if (RandomAccess.GetLength(handle) != task.TotalBytes) RandomAccess.SetLength(handle, task.TotalBytes);
        task.CompletedBytes = task.Segments.Sum(s => s.Done);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? first = null; object errorLock = new();
        var workers = new List<Task>();
        foreach (var seg in task.Segments.ToArray())
        {
            if (seg.Done >= seg.End - seg.Start) continue;
            workers.Add(Task.Run(async () =>
            {
                try { await DownloadRangeAsync(task, settings, handle, seg, linked.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { if (ct.IsCancellationRequested) throw; }
                catch (Exception ex) { lock (errorLock) { first ??= ex; } linked.Cancel(); }
            }, CancellationToken.None));
        }
        try { await Task.WhenAll(workers).ConfigureAwait(false); } catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        ct.ThrowIfCancellationRequested();
        if (first != null) throw first;
        if (task.Segments.Any(s => s.Done != s.End - s.Start) || task.CompletedBytes < task.TotalBytes) throw new IOException("下载连接提前结束，尚未收到完整文件。");
        RandomAccess.FlushToDisk(handle);
    }

    async Task DownloadRangeAsync(DownloadTask task, AppSettings settings, SafeFileHandle handle, SegmentProgress seg, CancellationToken ct)
    {
        long length = seg.End - seg.Start;
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            while (seg.Done < length)
            {
                ct.ThrowIfCancellationRequested();
                long pos = seg.Start + seg.Done;
                using var req = Request(task, HttpMethod.Get, task.Url);
                req.Headers.Range = new RangeHeaderValue(pos, seg.End - 1);
                if (!string.IsNullOrEmpty(task.IfRange)) req.Headers.TryAddWithoutValidation("If-Range", task.IfRange);
                using var resp = await SendIdleAsync(_http, req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!resp.IsSuccessStatusCode) throw new HttpStatusException((int)resp.StatusCode);
                if (resp.StatusCode != HttpStatusCode.PartialContent) throw new IOException("服务器没有按分段请求返回数据。");
                var range = resp.Content.Headers.ContentRange;
                if (range == null || range.From != pos) throw new IOException("服务器返回的数据位置不正确。");
                if (range.Length.HasValue && task.TotalBytes > 0 && range.Length.Value != task.TotalBytes) throw new FatalDownloadException("服务器上的文件在下载期间发生了变化，请重新开始下载。");
                await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                while (seg.Done < length)
                {
                    int want = (int)Math.Min(buffer.Length, length - seg.Done);
                    int n = await ReadIdleAsync(stream, buffer.AsMemory(0, want), ct).ConfigureAwait(false);
                    if (n <= 0) break;
                    await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, n), pos, ct).ConfigureAwait(false);
                    pos += n; seg.Done += n; task.AddProgress(n);
                    await _governor.ThrottleAsync(task.Id, n, settings.GlobalLimitBytesPerSec, task.SpeedLimitBytesPerSec, ct).ConfigureAwait(false);
                }
                if (seg.Done < length) throw new IOException("网络连接中断，分段尚未传完。");
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    async Task DownloadSingleAsync(DownloadTask task, AppSettings settings, string part, bool supportsRange, CancellationToken ct)
    {
        bool canResume = supportsRange && task.CompletedBytes > 0 && File.Exists(part) && new FileInfo(part).Length >= task.CompletedBytes;
        if (!canResume) { task.CompletedBytes = 0; try { if (File.Exists(part)) File.Delete(part); } catch { } }
        CheckSpace(task, part);
        using var handle = File.OpenHandle(part, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, FileOptions.Asynchronous);
        if (!canResume) { RandomAccess.SetLength(handle, 0); if (task.TotalBytes > 0) RandomAccess.SetLength(handle, task.TotalBytes); }
        else if (task.TotalBytes > 0 && RandomAccess.GetLength(handle) != task.TotalBytes) RandomAccess.SetLength(handle, task.TotalBytes);
        long pos = canResume ? task.CompletedBytes : 0;
        using var req = Request(task, HttpMethod.Get, task.Url);
        if (canResume) { req.Headers.Range = new RangeHeaderValue(pos, null); if (!string.IsNullOrEmpty(task.IfRange)) req.Headers.TryAddWithoutValidation("If-Range", task.IfRange); }
        using var resp = await SendIdleAsync(_http, req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new HttpStatusException((int)resp.StatusCode);
        if (canResume && resp.StatusCode == HttpStatusCode.OK) { pos = 0; task.CompletedBytes = 0; RandomAccess.SetLength(handle, 0); }
        else if (canResume && resp.StatusCode == HttpStatusCode.PartialContent) { var cr = resp.Content.Headers.ContentRange; if (cr?.From != pos) throw new IOException("服务器返回的续传位置不正确。"); if (cr.Length.HasValue && task.TotalBytes > 0 && cr.Length.Value != task.TotalBytes) throw new FatalDownloadException("服务器上的文件已经发生变化，请重新开始下载。"); }
        long? total = task.TotalBytes > 0 ? task.TotalBytes : resp.Content.Headers.ContentLength.HasValue ? pos + resp.Content.Headers.ContentLength.Value : null;
        if (total.HasValue) { task.TotalBytes = total.Value; if (RandomAccess.GetLength(handle) != total.Value) RandomAccess.SetLength(handle, total.Value); }
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            while (true)
            {
                int n = await ReadIdleAsync(stream, buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (n <= 0) break;
                await RandomAccess.WriteAsync(handle, buffer.AsMemory(0, n), pos, ct).ConfigureAwait(false);
                pos += n; task.AddProgress(n);
                await _governor.ThrottleAsync(task.Id, n, settings.GlobalLimitBytesPerSec, task.SpeedLimitBytesPerSec, ct).ConfigureAwait(false);
            }
            if (total.HasValue && pos < total.Value) throw new IOException("网络连接中断，文件尚未传完。");
            if (total.HasValue && pos > total.Value) throw new IOException("服务器返回的数据超出了文件应有的大小。");
            task.TotalBytes = pos; task.CompletedBytes = pos; RandomAccess.FlushToDisk(handle);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    static void CheckSpace(DownloadTask task, string part)
    {
        if (task.TotalBytes <= 0) return;
        bool exists = File.Exists(part); long existing = exists ? new FileInfo(part).Length : 0;
        if (existing >= task.TotalBytes) return;
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(part));
            if (string.IsNullOrEmpty(root)) return;
            var drive = new DriveInfo(root);
            long needed = task.TotalBytes - (exists ? Math.Min(existing, task.CompletedBytes) : 0);
            if (drive.AvailableFreeSpace < needed + 8 * 1024 * 1024) throw new FatalDownloadException($"磁盘空间不足。这个任务还需要约 {ByteText.Format(needed)}，请清理空间或更换下载目录。");
        }
        catch (FatalDownloadException) { throw; }
        catch { }
    }

    // ---------- HLS ----------
    async Task DownloadHlsAsync(DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        string playlistUrl = task.Url; string text = ""; Uri baseUri = new Uri(task.Url);
        for (int depth = 0; depth < 4; depth++)
        {
            using var req = Request(task, HttpMethod.Get, playlistUrl);
            using var resp = await SendIdleAsync(_http, req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new HttpStatusException((int)resp.StatusCode);
            task.ContentType = resp.Content.Headers.ContentType?.MediaType;
            var bytes = await ReadContentIdleAsync(resp.Content, ct).ConfigureAwait(false);
            if (bytes.Length > 16 * 1024 * 1024) throw new FatalDownloadException("视频列表文件异常庞大，暂时无法解析。");
            text = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
            if (!text.Contains("#EXTM3U", StringComparison.OrdinalIgnoreCase)) throw new FatalDownloadException("这个地址返回的不是有效的视频列表，暂时无法下载。");
            baseUri = resp.RequestMessage?.RequestUri ?? new Uri(playlistUrl);
            if (!text.Contains("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase)) break;
            string? best = null; long bestBandwidth = -1; string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (!line.StartsWith("#EXT-X-STREAM-INF", StringComparison.OrdinalIgnoreCase)) continue;
                long bw = 0; var m = Regex.Match(line, @"(?:^|[:,])BANDWIDTH=(\d+)"); if (m.Success) long.TryParse(m.Groups[1].Value, out bw);
                int j = i + 1; while (j < lines.Length && (lines[j].Trim().Length == 0 || lines[j].Trim().StartsWith("#"))) j++;
                if (j < lines.Length && bw > bestBandwidth) { bestBandwidth = bw; best = lines[j].Trim(); }
            }
            if (best == null) throw new FatalDownloadException("没有在视频列表中找到可用的清晰度。");
            playlistUrl = new Uri(baseUri, best).AbsoluteUri;
            if (depth == 3) throw new FatalDownloadException("视频列表嵌套层数过多，暂时无法解析。");
        }
        var lines2 = text.Replace("\r\n", "\n").Split('\n');
        if (!lines2.Any(l => l.Trim().Equals("#EXT-X-ENDLIST", StringComparison.OrdinalIgnoreCase))) throw new FatalDownloadException("这是直播或尚未结束的视频流，暂时无法下载。");
        foreach (var l in lines2)
        {
            var line = l.Trim();
            if (!line.StartsWith("#EXT-X-KEY", StringComparison.OrdinalIgnoreCase)) continue;
            var method = Regex.Match(line, @"METHOD=([A-Za-z0-9\-]+)"); if (method.Success && !method.Groups[1].Value.Equals("NONE", StringComparison.OrdinalIgnoreCase)) throw new FatalDownloadException("这个视频流经过加密，目前不支持下载加密的视频。");
        }
        if (lines2.Any(l => l.Trim().StartsWith("#EXT-X-BYTERANGE", StringComparison.OrdinalIgnoreCase))) throw new FatalDownloadException("这个视频流把同一个文件拆成了多个范围，目前不支持这种形式，已停止下载以免得到损坏的文件。");
        bool fmp4 = lines2.Any(l => l.Trim().StartsWith("#EXT-X-MAP", StringComparison.OrdinalIgnoreCase)); string? initUrl = null;
        var initUrls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var l in lines2)
        {
            var m = Regex.Match(l.Trim(), "^#EXT-X-MAP:.*URI=\"([^\"]+)\"");
            if (m.Success) { initUrls.Add(new Uri(baseUri, m.Groups[1].Value).AbsoluteUri); fmp4 = true; }
        }
        if (initUrls.Count > 1) throw new FatalDownloadException("这个视频流会在中途切换初始化段，目前不支持这种形式，已停止下载以免得到损坏的文件。");
        initUrl = initUrls.FirstOrDefault();
        var segments = new List<HlsSegment>(); double nextDuration = 0; int index = 0;
        foreach (var raw in lines2)
        {
            var line = raw.Trim(); if (line.Length == 0) continue;
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase)) { var s = line[8..].Split(',')[0]; double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out nextDuration); continue; }
            if (line.StartsWith("#")) continue;
            string abs; try { abs = new Uri(baseUri, line).AbsoluteUri; } catch { throw new FatalDownloadException("视频列表里有一个无法识别的分片地址。"); }
            segments.Add(new HlsSegment { Url = abs, Duration = nextDuration, Index = index++ }); nextDuration = 0;
        }
        if (segments.Count == 0) throw new FatalDownloadException("这个视频列表里没有可下载的画面分片。");
        string ext = fmp4 ? ".mp4" : ".ts";
        if (task.AutoFileName || string.IsNullOrWhiteSpace(task.FileName) || task.FileName == "下载任务" || string.IsNullOrEmpty(Path.GetExtension(task.FileName)) || task.FileName.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
        {
            string stem = "视频"; try { var n = Path.GetFileName(baseUri.AbsolutePath); if (!string.IsNullOrWhiteSpace(n)) stem = Path.GetFileNameWithoutExtension(n); } catch { }
            if (string.IsNullOrWhiteSpace(stem)) stem = "视频"; task.FileName = ByteText.FileSafe(stem) + ext; task.AutoFileName = false;
        }
        if (task.StartedAt == null) task.StartedAt = DateTime.Now;
        string temp = AppPaths.HlsTempDirectory(task); Directory.CreateDirectory(temp);
        bool same = task.IsHlsPrepared && task.HlsSegments != null && task.HlsSegments.Count == segments.Count && task.HlsInitUrl == initUrl && !string.IsNullOrEmpty(task.FileName) && task.HlsSegments.Zip(segments).All(p => p.First.Url == p.Second.Url);
        if (!same) { task.IsHlsPrepared = true; task.HlsSegments = segments; task.HlsInitUrl = initUrl; task.HlsDone = new(); task.HlsProgress = new(); task.Segments.Clear(); task.SupportsRange = false; task.CompletedBytes = 0; if (Directory.Exists(temp)) Directory.Delete(temp, true); Directory.CreateDirectory(temp); }
        else task.HlsSegments = segments;
        if (task.HlsProgress.Count == 0) foreach (var i in task.HlsDone) task.HlsProgress[i] = 1;
        int initSize = 0; string initFile = Path.Combine(temp, "init.bin");
        if (initUrl != null && !File.Exists(initFile)) await DownloadHlsFileAsync(task, settings, initUrl, initFile, ct).ConfigureAwait(false);
        if (initUrl != null && File.Exists(initFile)) initSize = (int)Math.Min(int.MaxValue, new FileInfo(initFile).Length);
        long existingBytes = initSize; List<int> remove = new();
        foreach (var i in task.HlsProgress.Keys.ToArray())
        {
            var f = Path.Combine(temp, $"seg_{i:D6}.bin");
            if (File.Exists(f)) existingBytes += new FileInfo(f).Length; else remove.Add(i);
        }
        foreach (var i in remove) task.HlsProgress.TryRemove(i, out _);
        task.CompletedBytes = existingBytes;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct); Exception? first = null; object errorLock = new();
        var pending = new System.Collections.Concurrent.ConcurrentQueue<int>(); for (int i = 0; i < segments.Count; i++) if (!task.HlsProgress.ContainsKey(i)) pending.Enqueue(i);
        int parallel = Math.Min(Math.Clamp(settings.MaxConnectionsPerTask, 1, 64), Math.Max(1, pending.Count));
        var workers = new List<Task>();
        for (int w = 0; w < parallel; w++)
        {
            workers.Add(Task.Run(async () =>
            {
                try
                {
                    while (pending.TryDequeue(out int i))
                    {
                        string file = Path.Combine(temp, $"seg_{i:D6}.bin"); string tmp = file + ".tmp";
                        using (var req = Request(task, HttpMethod.Get, segments[i].Url)) using (var resp = await SendIdleAsync(_http, req, HttpCompletionOption.ResponseHeadersRead, linked.Token).ConfigureAwait(false))
                        {
                            if (!resp.IsSuccessStatusCode) throw new HttpStatusException((int)resp.StatusCode);
                            await using var input = await resp.Content.ReadAsStreamAsync(linked.Token).ConfigureAwait(false); await using var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
                            var buf = ArrayPool<byte>.Shared.Rent(65536); try { while (true) { int n = await ReadIdleAsync(input, buf.AsMemory(0, buf.Length), linked.Token).ConfigureAwait(false); if (n <= 0) break; await output.WriteAsync(buf.AsMemory(0, n), linked.Token).ConfigureAwait(false); task.AddProgress(n); await _governor.ThrottleAsync(task.Id, n, settings.GlobalLimitBytesPerSec, task.SpeedLimitBytesPerSec, linked.Token).ConfigureAwait(false); } } finally { ArrayPool<byte>.Shared.Return(buf); }
                            await output.FlushAsync(linked.Token).ConfigureAwait(false);
                        }
                        File.Move(tmp, file, true); task.HlsProgress[i] = 1;
                    }
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                catch (Exception ex) { lock (errorLock) { first ??= ex; } linked.Cancel(); }
            }, CancellationToken.None));
        }
        await Task.WhenAll(workers).ConfigureAwait(false); ct.ThrowIfCancellationRequested(); if (first != null) throw first;
        if (task.HlsProgress.Count < segments.Count) throw new IOException("视频分片尚未全部下载完成。");
        string part = AppPaths.PartPath(task);
        await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            if (initUrl != null && File.Exists(initFile)) await CopyLocalAsync(initFile, output, ct).ConfigureAwait(false);
            for (int i = 0; i < segments.Count; i++) { string f = Path.Combine(temp, $"seg_{i:D6}.bin"); if (!File.Exists(f)) throw new IOException("视频分片文件丢失，需要重新下载。"); await CopyLocalAsync(f, output, ct).ConfigureAwait(false); }
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        long finalLen = new FileInfo(part).Length; task.TotalBytes = finalLen; task.CompletedBytes = finalLen;
        try { Directory.Delete(temp, true); } catch { }
    }

    async Task DownloadHlsFileAsync(DownloadTask task, AppSettings settings, string url, string file, CancellationToken ct)
    {
        using var req = Request(task, HttpMethod.Get, url); using var resp = await SendIdleAsync(_http, req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new HttpStatusException((int)resp.StatusCode);
        string tmp = file + ".tmp"; await using (var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false)) await using (var output = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous)) { var buffer = new byte[65536]; while (true) { int n = await ReadIdleAsync(input, buffer, ct).ConfigureAwait(false); if (n <= 0) break; await output.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false); } await output.FlushAsync(ct).ConfigureAwait(false); }
        File.Move(tmp, file, true);
    }
    static async Task CopyLocalAsync(string file, FileStream output, CancellationToken ct)
    {
        await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan); await input.CopyToAsync(output, 1024 * 1024, ct).ConfigureAwait(false);
    }
}
