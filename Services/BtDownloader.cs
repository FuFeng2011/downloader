using FufengNext.Models;
using MonoTorrent;
using MonoTorrent.Client;

namespace FufengNext.Services;

/// <summary>Managed BitTorrent transfer. Downloads into a private staging folder and returns it for an atomic publish.</summary>
public static class BtDownloader
{
    static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(75);
    static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(150);
    // 无追踪器的磁力链接只靠 DHT；部分网络无法完成 DHT 引导时，用公开追踪器补充节点发现。
    static readonly string[] PublicTrackers =
    {
        "udp://tracker.opentrackr.org:1337/announce",
        "udp://open.stealth.si:80/announce",
        "udp://tracker.torrent.eu.org:451/announce",
        "udp://open.demonii.com:1337/announce",
        "udp://tracker.qu.ax:6969/announce",
        "udp://tracker.dler.org:6969/announce",
        "http://tracker.opentrackr.org:1337/announce"
    };
    public static async Task<string> DownloadAsync(DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string stage = AppPaths.BtTempDirectory(task);
        Directory.CreateDirectory(stage);
        ClientEngine? engine = null; TorrentManager? manager = null; bool stopped = false;
        try
        {
            long taskCap = task.SpeedLimitBytesPerSec, globalCap = settings.GlobalLimitBytesPerSec;
            long cap = taskCap > 0 && globalCap > 0 ? Math.Min(taskCap, globalCap) : Math.Max(taskCap, globalCap);
            int rate = (int)Math.Clamp(cap, 0, int.MaxValue);
            int peers = Math.Clamp(settings.MaxConnectionsPerTask, 1, 64);
            Directory.CreateDirectory(AppPaths.BtCacheDirectory);
            var engineSettings = new EngineSettingsBuilder
            {
                CacheDirectory = AppPaths.BtCacheDirectory, AllowPortForwarding = false, AllowLocalPeerDiscovery = true,
                AutoSaveLoadDhtCache = false, AutoSaveLoadFastResume = false, AutoSaveLoadMagnetLinkMetadata = true,
                MaximumConnections = Math.Max(60, peers * 2), MaximumDownloadRate = rate, UsePartialFiles = false
            }.ToSettings();
            engine = new ClientEngine(engineSettings);
            var torrentSettings = new TorrentSettingsBuilder { AllowDht = true, AllowPeerExchange = true, AllowInitialSeeding = false, CreateContainingDirectory = false, MaximumConnections = peers, MaximumDownloadRate = rate, UploadSlots = 4, MaximumUploadRate = 1024 * 1024 }.ToSettings();
            bool stored = !string.IsNullOrWhiteSpace(task.SourcePath) && File.Exists(task.SourcePath); bool addFallbackTrackers = false;
            if (stored)
            {
                Torrent torrent;
                try { torrent = Torrent.Load(task.SourcePath!); } catch { throw new FatalDownloadException("种子信息无法读取，请重新添加这个任务。"); }
                manager = await engine.AddAsync(torrent, stage, torrentSettings).ConfigureAwait(false);
            }
            else if (task.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                MagnetLink magnet;
                if (!MagnetLink.TryParse(task.Url, out magnet!)) throw new FatalDownloadException("磁力链接格式不正确，请更换链接后重试。");
                manager = await engine.AddAsync(magnet, stage, torrentSettings).ConfigureAwait(false);
                addFallbackTrackers = magnet.AnnounceUrls.Count == 0;
            }
            else throw new FatalDownloadException("找不到这个种子任务的原始信息，请重新添加种子文件或更换链接。");
            await manager.StartAsync().ConfigureAwait(false);
            if (addFallbackTrackers)
            {
                foreach (string tracker in PublicTrackers)
                {
                    try { await manager.TrackerManager.AddTrackerAsync(new Uri(tracker)).ConfigureAwait(false); } catch { /* 一个公开追踪器不可用不影响其余节点发现方式。 */ }
                }
            }
            if (!manager.HasMetadata)
            {
                using var metaCts = CancellationTokenSource.CreateLinkedTokenSource(ct); metaCts.CancelAfter(MetadataTimeout);
                try { await manager.WaitForMetadataAsync(metaCts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TransientDownloadException("暂时没有获取到种子信息。可能没有可用节点，或网络暂时不通。"); }
            }
            ct.ThrowIfCancellationRequested();
            var meta = manager.Torrent ?? throw new TransientDownloadException("暂时没有获取到种子信息。可能没有可用节点，或网络暂时不通。");
            if (meta.Files == null || meta.Files.Count == 0) throw new FatalDownloadException("这个种子文件里没有可下载的文件。");
            string? displayName = meta.Files.Count == 1 ? Path.GetFileName(meta.Files[0].Path.Replace('/', Path.DirectorySeparatorChar)) : meta.Name;
            if (string.IsNullOrWhiteSpace(displayName)) displayName = meta.Name;
            if (!string.IsNullOrWhiteSpace(displayName)) task.FileName = ByteText.FileSafe(displayName);
            task.AutoFileName = false; task.TotalBytes = meta.Size; task.StartedAt ??= DateTime.Now; task.IsPreparingStorage = true;
            long present = 0; try { present = Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length); } catch { }
            long needed = Math.Max(0, meta.Size - present);
            if (needed > 0)
            {
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(stage))!);
                    if (drive.IsReady && drive.AvailableFreeSpace < needed + 1048576) throw new FatalDownloadException("下载目录所在磁盘的可用空间不足，请清理空间或更换保存位置后重试。");
                }
                catch (FatalDownloadException) { throw; }
                catch { }
            }
            long lastBytes = -1; DateTime lastActivity = DateTime.UtcNow;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(500, ct).ConfigureAwait(false);
                if (manager.State == TorrentState.Error) throw new TransientDownloadException("种子连接出现异常，进度已保留。");
                double progress = Math.Clamp(manager.Progress, 0, 100);
                long bytes = Math.Min(meta.Size, (long)(meta.Size * (progress / 100.0)));
                if (bytes != lastBytes) { lastBytes = bytes; lastActivity = DateTime.UtcNow; }
                if (manager.State is TorrentState.Hashing or TorrentState.HashingPaused or TorrentState.FetchingHashes or TorrentState.Metadata or TorrentState.Starting) lastActivity = DateTime.UtcNow;
                task.TotalBytes = meta.Size; task.CompletedBytes = bytes;
                if (bytes > 0) task.IsPreparingStorage = false;
                if (manager.Complete) break;
                if (DateTime.UtcNow - lastActivity > StallTimeout) throw new TransientDownloadException("暂时没有节点传来新的数据，进度已保留。");
            }
            task.IsPreparingStorage = false; task.CompletedBytes = meta.Size;
            await manager.StopAsync(TimeSpan.FromSeconds(8)).ConfigureAwait(false); stopped = true;
            engine.Dispose(); engine = null;
            return stage;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (FatalDownloadException) { throw; }
        catch (TransientDownloadException) { throw; }
        catch { throw new TransientDownloadException("种子传输暂时中断，进度已保留。"); }
        finally
        {
            if (!stopped && manager != null) { try { await manager.StopAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { } }
            try { engine?.Dispose(); } catch { }
        }
    }
}