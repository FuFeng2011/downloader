using System.Buffers.Binary;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FufengNext.Services;

/// <summary>Chromium native-messaging shim. stdout is a framed protocol: never print diagnostics here.</summary>
public static class NativeMessagingHost
{
    const int MaxIncoming = 256 * 1024;
    static readonly HttpClient Http = CreateClient();
    static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromMilliseconds(450) };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(28) };
    }

    public static int Run()
    {
        try
        {
            using var input = Console.OpenStandardInput();
            using var output = Console.OpenStandardOutput();
            var lenBytes = new byte[4];
            while (true)
            {
                int got = ReadSome(input, lenBytes);
                if (got == 0) return 0;
                if (got != 4) return 0;
                uint len = BinaryPrimitives.ReadUInt32LittleEndian(lenBytes);
                if (len == 0 || len > MaxIncoming) return 0;
                var body = new byte[len];
                if (ReadSome(input, body) != len) return 0;
                string reply;
                try { reply = HandleAsync(Encoding.UTF8.GetString(body)).GetAwaiter().GetResult(); }
                catch { reply = "{\"ok\":false,\"error\":\"本机下载器暂时没有响应。\"}"; }
                var bytes = Encoding.UTF8.GetBytes(reply);
                var prefix = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(prefix, (uint)bytes.Length);
                output.Write(prefix); output.Write(bytes); output.Flush();
            }
        }
        catch { return 0; }
    }

    static int ReadSome(Stream s, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = s.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    static async Task<string> HandleAsync(string body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (!root.TryGetProperty("type", out var typeElement)) return "{\"ok\":false,\"error\":\"消息格式不正确。\"}";
        string type = typeElement.GetString() ?? "";
        if (type == "ping") return "{\"ok\":true,\"app\":\"fufeng-next\"}";
        if (type != "add") return "{\"ok\":false,\"error\":\"不支持这个操作。\"}";
        var response = await FindAsync().ConfigureAwait(false);
        if (response == null)
        {
            try { Process.Start(new ProcessStartInfo(Environment.ProcessPath ?? AppPaths.ExePath, "--autostart") { UseShellExecute = false }); } catch { }
            for (int i = 0; i < 24 && response == null; i++) { await Task.Delay(250).ConfigureAwait(false); response = await FindAsync().ConfigureAwait(false); }
        }
        if (response == null) return "{\"ok\":false,\"error\":\"扶风下载器没有启动成功。\"}";
        using var request = new HttpRequestMessage(HttpMethod.Post, response.Value.Base + "/add") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Origin", BrowserBridge.ExtensionOrigin);
        using var reply = await Http.SendAsync(request).ConfigureAwait(false);
        return await reply.Content.ReadAsStringAsync().ConfigureAwait(false);
    }

    static async Task<(string Base, int Port)?> FindAsync()
    {
        // Probe all candidate loopback ports together; sequential connects to closed ports are slow on Windows.
        var found = await Task.WhenAll(Enumerable.Range(32129, 11).Select(ProbeAsync)).ConfigureAwait(false);
        return found.FirstOrDefault(x => x.HasValue);
    }

    static async Task<(string Base, int Port)?> ProbeAsync(int port)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/ping");
            req.Headers.TryAddWithoutValidation("Origin", BrowserBridge.ExtensionOrigin);
            using var res = await Http.SendAsync(req).ConfigureAwait(false);
            if (!res.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync().ConfigureAwait(false));
            if (doc.RootElement.TryGetProperty("app", out var app) && app.GetString() == "fufeng-next") return ("http://127.0.0.1:" + port, port);
        }
        catch { return null; }
        return null;
    }
}
