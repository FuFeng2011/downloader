using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;

namespace FufengNext.Services;

/// <summary>A download handed over by our own browser extension. Everything here is untrusted input.</summary>
public sealed class BrowserIncoming
{
    public string Url { get; set; } = "";
    public string? FileName { get; set; }
    public string? Referer { get; set; }
    public string? Cookie { get; set; }
    public string? UserAgent { get; set; }
    public long Size { get; set; }
    public string? AudioUrl { get; set; }
    public string? AudioCookie { get; set; }
}

/// <summary>One media candidate found by the browser. Session cookies stay in memory only.</summary>
public sealed class BrowserSniffItem
{
    public string Url { get; set; } = "";
    public string? Cookie { get; set; }
    public string Kind { get; set; } = "video";
}

public sealed class BrowserSniffReport
{
    public int TabId { get; set; }
    public string? Title { get; set; }
    public string? PageUrl { get; set; }
    public string? UserAgent { get; set; }
    public List<BrowserSniffItem> Items { get; set; } = new();
    public DateTime SeenAt { get; set; }
}

/// <summary>Loopback-only receiver for the companion extension. Deliberately has no remote/update/logging endpoint.</summary>
public sealed class BrowserBridge : IDisposable
{
    public const string ExtensionOrigin = "chrome-extension://beicpeojgggaacindnnaolggaachoccn";
    readonly DownloadCoordinator _coordinator;
    readonly CancellationTokenSource _stop = new();
    readonly object _sniffGate = new();
    readonly Dictionary<int, BrowserSniffReport> _sniffByTab = new();
    TcpListener? _listener;
    public int Port { get; private set; }
    public event Action<BrowserIncoming>? Requested;

    public BrowserBridge(DownloadCoordinator coordinator) { _coordinator = coordinator; }
    public List<BrowserSniffReport> SniffSnapshot() { lock (_sniffGate) return _sniffByTab.Values.OrderByDescending(r => r.SeenAt).ToList(); }

    public void Start()
    {
        for (int port = 32129; port <= 32139; port++)
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            try { listener.Start(32); _listener = listener; Port = port; break; }
            catch (SocketException) { listener.Stop(); }
        }
        if (_listener == null) return;
        _ = Task.Run(() => AcceptLoopAsync(_stop.Token));
    }

    async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var client = await _listener!.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                _ = Task.Run(() => HandleAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (ct.IsCancellationRequested) break; }
            catch { /* one malformed local connection must not stop take-over */ }
        }
    }

    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    async Task HandleAsync(TcpClient client, CancellationToken ct)
    {
        string? allowedOrigin = null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            var token = timeout.Token;
            using var stream = client.GetStream();
            var head = await ReadHeadAsync(stream, token).ConfigureAwait(false);
            if (head == null) return;
            var lines = head.Split("\r\n");
            var first = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) { await ReplyAsync(stream, 400, new { ok = false, error = "请求格式不正确。" }, null, token); return; }
            string method = first[0], path = first[1];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
            string? origin = headers.GetValueOrDefault("Origin");
            int q = path.IndexOf('?'); if (q >= 0) path = path[..q];
            // Real Chromium sends Origin on the extension's POST, but omits it on a no-cors GET fetch.
            // A browser web page cannot omit Origin; exact-origin POST remains the only way to enqueue.
            if (string.Equals(origin, ExtensionOrigin, StringComparison.Ordinal)) allowedOrigin = origin;
            else if (origin == null && method == "GET" && path == "/ping") allowedOrigin = "*";
            else { await ReplyAsync(stream, 403, new { ok = false, error = "只接受随附的扶风下载器扩展。" }, null, token); return; }
            if (method == "OPTIONS")
            {
                await ReplyAsync(stream, 204, null, allowedOrigin, token); return;
            }
            if (method == "GET" && path == "/ping")
            {
                var s = _coordinator.Settings;
                await ReplyAsync(stream, 200, new { ok = true, app = "fufeng-next", version = AppPaths.VersionDisplay, enabled = s.BrowserTakeoverEnabled, confirm = s.BrowserConfirmBeforeDownload, floating = s.ShowFloatingButton }, allowedOrigin, token); return;
            }
            if (method == "POST" && path == "/add")
            {
                int len = 0; bool declared = headers.TryGetValue("Content-Length", out var lenText) && int.TryParse(lenText, out len);
                if (!declared || len > 96 * 1024)
                {
                    // Drain a bounded rejected body before closing: closing with unread bytes can reset the reply on Windows.
                    if (declared && len <= 1024 * 1024) { var discard = new byte[len]; await stream.ReadExactlyAsync(discard, token).ConfigureAwait(false); }
                    await ReplyAsync(stream, 413, new { ok = false, error = "下载信息过大或格式不正确。" }, allowedOrigin, token); return;
                }
                if (!declared || len <= 0) { await ReplyAsync(stream, 413, new { ok = false, error = "下载信息过大或格式不正确。" }, allowedOrigin, token); return; }
                var body = new byte[len]; await stream.ReadExactlyAsync(body, token).ConfigureAwait(false);
                if (!_coordinator.Settings.BrowserTakeoverEnabled) { await ReplyAsync(stream, 403, new { ok = false, error = "浏览器接管已在扶风下载器中关闭。" }, allowedOrigin, token); return; }
                if (!headers.TryGetValue("Content-Type", out var type) || !type.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) { await ReplyAsync(stream, 415, new { ok = false, error = "只接受本机扩展发来的下载信息。" }, allowedOrigin, token); return; }
                BrowserIncoming? incoming;
                try { incoming = JsonSerializer.Deserialize<BrowserIncoming>(body, JsonOptions); } catch (JsonException) { await ReplyAsync(stream, 400, new { ok = false, error = "下载信息无法识别。" }, allowedOrigin, token); return; }
                if (incoming == null) return;
                string? error = Sanitize(incoming);
                if (error != null) { await ReplyAsync(stream, 400, new { ok = false, error }, allowedOrigin, token); return; }
                if (!_coordinator.Settings.BrowserTakeoverEnabled) { await ReplyAsync(stream, 403, new { ok = false, error = "浏览器接管已在扶风下载器中关闭。" }, allowedOrigin, token); return; }
                Requested?.Invoke(incoming);
                await ReplyAsync(stream, 200, new { ok = true, mode = _coordinator.Settings.BrowserConfirmBeforeDownload ? "confirm" : "queued" }, allowedOrigin, token); return;
            }
            if (method == "POST" && path == "/sniff")
            {
                int length = 0; bool hasLength = headers.TryGetValue("Content-Length", out var sniffLen) && int.TryParse(sniffLen, out length);
                if (!hasLength || length <= 0 || length > 256 * 1024)
                {
                    if (hasLength && length > 0 && length <= 1024 * 1024) { var discard = new byte[length]; await stream.ReadExactlyAsync(discard, token).ConfigureAwait(false); }
                    await ReplyAsync(stream, 413, new { ok = false, error = "资源列表过大或格式不正确。" }, allowedOrigin, token); return;
                }
                var reportBody = new byte[length]; await stream.ReadExactlyAsync(reportBody, token).ConfigureAwait(false);
                if (!_coordinator.Settings.BrowserTakeoverEnabled) { lock (_sniffGate) _sniffByTab.Clear(); await ReplyAsync(stream, 403, new { ok = false, error = "浏览器接管已在扶风下载器中关闭。" }, allowedOrigin, token); return; }
                if (!headers.TryGetValue("Content-Type", out var sniffType) || !sniffType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)) { await ReplyAsync(stream, 415, new { ok = false, error = "只接受本机扩展发来的资源列表。" }, allowedOrigin, token); return; }
                BrowserSniffReport? report;
                try { report = JsonSerializer.Deserialize<BrowserSniffReport>(reportBody, JsonOptions); } catch (JsonException) { await ReplyAsync(stream, 400, new { ok = false, error = "资源列表无法识别。" }, allowedOrigin, token); return; }
                if (report == null) return;
                Sanitize(report);
                lock (_sniffGate) { if (report.Items.Count == 0) _sniffByTab.Remove(report.TabId); else _sniffByTab[report.TabId] = report; }
                await ReplyAsync(stream, 200, new { ok = true, count = report.Items.Count }, allowedOrigin, token); return;
            }
            await ReplyAsync(stream, 404, new { ok = false, error = "没有这个功能。" }, allowedOrigin, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception) { try { if (client.Connected) await ReplyAsync(client.GetStream(), 400, new { ok = false, error = "请求没有完成。" }, allowedOrigin, CancellationToken.None); } catch { } }
        finally { client.Dispose(); }
    }

    static string? Sanitize(BrowserIncoming r)
    {
        r.Url = (r.Url ?? "").Trim();
        if (r.Url.Length > 16000 || !Uri.TryCreate(r.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0) return "只接受普通的网页下载链接。";
        r.FileName = Clean(r.FileName, 240);
        if (r.FileName != null) { r.FileName = Path.GetFileName(r.FileName); if (string.IsNullOrWhiteSpace(r.FileName) || r.FileName is "." or "..") r.FileName = null; }
        r.Referer = Clean(r.Referer, 8000);
        if (r.Referer != null && (!Uri.TryCreate(r.Referer, UriKind.Absolute, out var ru) || ru.Scheme is not ("http" or "https"))) return "来源页面地址不正确。";
        r.Cookie = Clean(r.Cookie, 48000);
        r.UserAgent = Clean(r.UserAgent, 1024);
        r.AudioUrl = Clean(r.AudioUrl, 16000);
        if (r.AudioUrl != null && (r.AudioUrl == r.Url || !Uri.TryCreate(r.AudioUrl, UriKind.Absolute, out var audio) || audio.Scheme is not ("http" or "https") || audio.UserInfo.Length > 0)) r.AudioUrl = null;
        r.AudioCookie = r.AudioUrl != null ? Clean(r.AudioCookie, 48000) : null;
        if (r.Size < 0) r.Size = 0;
        return null;
    }

    static string? Clean(string? value, int max)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var s = new string(value.Where(c => c != '\r' && c != '\n' && c != '\0').ToArray()).Trim();
        if (s.Length == 0) return null;
        return s.Length > max ? s[..max] : s;
    }
    static void Sanitize(BrowserSniffReport report)
    {
        report.Title = Clean(report.Title, 240);
        report.PageUrl = Clean(report.PageUrl, 8000);
        if (report.PageUrl != null && (!Uri.TryCreate(report.PageUrl, UriKind.Absolute, out var page) || page.Scheme is not ("http" or "https"))) report.PageUrl = null;
        report.UserAgent = Clean(report.UserAgent, 1024);
        var unique = new HashSet<string>(StringComparer.Ordinal); var items = new List<BrowserSniffItem>();
        foreach (var candidate in (report.Items ?? new()).Take(80))
        {
            string url = (candidate?.Url ?? "").Trim();
            if (url.Length is 0 or > 16000 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0) continue;
            if (!unique.Add(url)) continue;
            string kind = candidate?.Kind is "audio" or "hls" ? candidate.Kind : "video";
            items.Add(new BrowserSniffItem { Url = url, Cookie = Clean(candidate?.Cookie, 48000), Kind = kind });
            if (items.Count >= 40) break;
        }
        report.Items = items; report.SeenAt = DateTime.UtcNow;
    }

    static async Task<string?> ReadHeadAsync(NetworkStream stream, CancellationToken ct)
    {
        var bytes = new List<byte>(1024);
        var one = new byte[1];
        while (bytes.Count < 16384)
        {
            int n = await stream.ReadAsync(one, ct).ConfigureAwait(false);
            if (n == 0) return null;
            bytes.Add(one[0]);
            int c = bytes.Count;
            if (c >= 4 && bytes[c - 4] == '\r' && bytes[c - 3] == '\n' && bytes[c - 2] == '\r' && bytes[c - 1] == '\n') return Encoding.ASCII.GetString(bytes.ToArray(), 0, c - 4);
        }
        return null;
    }

    static async Task ReplyAsync(NetworkStream stream, int status, object? body, string? origin, CancellationToken ct)
    {
        var payload = body == null ? Array.Empty<byte>() : JsonSerializer.SerializeToUtf8Bytes(body, JsonOptions);
        var sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status).Append(status switch { 200 => " OK", 204 => " No Content", 400 => " Bad Request", 403 => " Forbidden", 404 => " Not Found", 413 => " Payload Too Large", 415 => " Unsupported Media Type", _ => " Error" }).Append("\r\n");
        sb.Append("Content-Type: application/json; charset=utf-8\r\nContent-Length: ").Append(payload.Length).Append("\r\n");
        sb.Append("Cache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nConnection: close\r\n");
        if (origin != null)
        {
            sb.Append("Access-Control-Allow-Origin: ").Append(origin).Append("\r\nVary: Origin\r\nAccess-Control-Allow-Private-Network: true\r\n");
            sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\nAccess-Control-Allow-Headers: Content-Type\r\nAccess-Control-Max-Age: 120\r\n");
        }
        sb.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct).ConfigureAwait(false);
        if (payload.Length > 0) await stream.WriteAsync(payload, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        try { _stop.Cancel(); _listener?.Stop(); } catch { }
        lock (_sniffGate) _sniffByTab.Clear();
        _stop.Dispose();
    }
}