using System.Diagnostics;

namespace FufengNext.Services;

/// <summary>Losslessly combines a video-only track and its separate audio track into one MP4.</summary>
public static class MediaMuxer
{
    public static string? FindFfmpeg()
    {
        string? configured = Environment.GetEnvironmentVariable("FUFENG_FFMPEG");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured)) return configured;
        foreach (var candidate in new[] { Path.Combine(AppPaths.AppDirectory, "tools", "ffmpeg.exe"), Path.Combine(AppPaths.AppDirectory, "ffmpeg.exe") })
            if (File.Exists(candidate)) return candidate;
        string? path = Environment.GetEnvironmentVariable("PATH");
        foreach (var folder in (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { string candidate = Path.Combine(folder.Trim().Trim('"'), "ffmpeg.exe"); if (File.Exists(candidate)) return candidate; } catch { }
        }
        return null;
    }

    public static async Task MuxAsync(string videoPart, string audioPart, string output, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string? ffmpeg = FindFfmpeg() ?? throw new FatalDownloadException("这段视频的画面和声音是分开传输的，但本机缺少合并组件，暂时无法合成完整视频。");
        try
        {
            int code = await RunAsync(ffmpeg, new[] { "-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-i", videoPart, "-i", audioPart, "-map", "0:v:0?", "-map", "1:a:0?", "-c", "copy", "-movflags", "+faststart", output }, ct).ConfigureAwait(false);
            if (code == 0 && File.Exists(output) && new FileInfo(output).Length > 0) return;
            ct.ThrowIfCancellationRequested();
            TryDelete(output);
            // Some sites deliver an audio codec that the MP4 container will not accept as-is. Transcode only the audio in that case.
            code = await RunAsync(ffmpeg, new[] { "-nostdin", "-y", "-hide_banner", "-loglevel", "error", "-i", videoPart, "-i", audioPart, "-map", "0:v:0?", "-map", "1:a:0?", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k", "-movflags", "+faststart", output }, ct).ConfigureAwait(false);
            if (code != 0 || !File.Exists(output) || new FileInfo(output).Length == 0) throw new FatalDownloadException("已取得视频画面和声音，但合并成完整视频时失败了。可以重试，或改用支持这种网站的下载方式。");
        }
        finally { ct.ThrowIfCancellationRequested(); TryDelete(output + ".partial"); }
    }

    static async Task<int> RunAsync(string exe, string[] args, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = psi };
        try { if (!process.Start()) throw new IOException(); } catch { throw new FatalDownloadException("无法启动音视频合并组件。"); }
        using var cancel = ct.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch { } });
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}