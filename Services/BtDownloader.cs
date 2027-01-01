using System.Reflection;
using FufengNext.Models;
using MonoTorrent;
using MonoTorrent.Client;

namespace FufengNext.Services;

/// <summary>Managed BitTorrent transfer. Downloads into a private staging folder and returns it for an atomic publish.</summary>
public static class BtDownloader
{
    static readonly TimeSpan MetadataTimeout = TimeSpan.FromSeconds(75);
    static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(150);
    static readonly TimeSpan PreparationTimeout = TimeSpan.FromSeconds(180);
    static readonly TimeSpan ValidationStallTimeout = TimeSpan.FromMinutes(3);
    // 无追踪器的磁力链接只靠 DHT；部分网络无法完成 DHT 引导时，用公开追踪器补充节点发现。
    static readonly string[] PublicTrackers =
    {
        "udp://tracker.opentrackr.org:1337/announce",
        "udp://open.stealth.si:80/announce",
        "udp://tracker.torrent.eu.org:451/announce",
        "udp://open.demonii.com:1337/announce",
        "udp://tracker.qu.ax:6969/announce",
        "udp://tracker.dler.org:6969/announce",
        "http://tracker.opentrackr.org:1337/announce",
        "udp://tracker.openbittorrent.com:6969/announce",
        "udp://exodus.desync.com:6969/announce",
        "udp://tracker.tiny-vps.com:6969/announce",
        "udp://tracker.cyberia.is:6969/announce",
        "udp://explodie.org:6969/announce",
        "udp://tracker.bittor.pw:1337/announce",
        "udp://tracker.moeking.me:6969/announce",
        "https://tracker.tamersunion.org:443/announce",
        "udp://open.nyaa.ro:6969/announce"
    };
    static EngineSettings MakeEngineSettings(string cache, int maxConnections, int rate) => new EngineSettingsBuilder
    {
        CacheDirectory = cache, AllowPortForwarding = false, AllowLocalPeerDiscovery = true,
        AutoSaveLoadDhtCache = false, AutoSaveLoadFastResume = false, AutoSaveLoadMagnetLinkMetadata = true,
        MaximumConnections = maxConnections, MaximumDownloadRate = rate, UsePartialFiles = false
    }.ToSettings();
    static TorrentSettings MakeTorrentSettings(int peers, int rate) => new TorrentSettingsBuilder
    {
        AllowDht = true, AllowPeerExchange = true, AllowInitialSeeding = false, CreateContainingDirectory = false,
        MaximumConnections = peers, MaximumDownloadRate = rate, UploadSlots = 4, MaximumUploadRate = 1024 * 1024
    }.ToSettings();

    public static async Task<string> DownloadAsync(DownloadTask task, AppSettings settings, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string stage = AppPaths.BtTempDirectory(task);
        Directory.CreateDirectory(stage);
        long taskCap = task.SpeedLimitBytesPerSec, globalCap = settings.GlobalLimitBytesPerSec;
        long cap = taskCap > 0 && globalCap > 0 ? Math.Min(taskCap, globalCap) : Math.Max(taskCap, globalCap);
        int rate = (int)Math.Clamp(cap, 0, int.MaxValue);
        // 迅雷这类客户端会同时维护大量连接；BT 单独用更高的连接预算，多保留几条候选链路来扛节点掉线。
        int peers = Math.Clamp(settings.BtMaxConnections, 16, 128);
        Directory.CreateDirectory(AppPaths.BtCacheDirectory);
        Torrent torrent;
        bool stored = !string.IsNullOrWhiteSpace(task.SourcePath) && File.Exists(task.SourcePath);
        if (stored)
        {
            try { torrent = Torrent.Load(task.SourcePath!); PrepareTorrent(torrent, null); } catch { throw new FatalDownloadException("种子信息无法读取，请重新添加这个任务。"); }
        }
        else if (task.Url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            if (!MagnetLink.TryParse(task.Url, out var magnet)) throw new FatalDownloadException("磁力链接格式不正确，请更换链接后重试。");
            var announce = magnet.AnnounceUrls.ToList();
            if (announce.Count == 0) announce.AddRange(PublicTrackers);
            string augmented = task.Url.TrimEnd().TrimEnd('&') + string.Concat(announce.Select(t => "&tr=" + Uri.EscapeDataString(t)));
            if (MagnetLink.TryParse(augmented, out var withTrackers) && withTrackers.AnnounceUrls.Count > 0) magnet = withTrackers;
            // 元数据按任务落盘：暂停后再继续直接复用，不再重新向节点请求种子信息或从 DHT 重新引导。
            string savedMeta = Path.Combine(AppPaths.BtCacheDirectory, "task-torrents", task.Id + ".torrent");
            Torrent? saved = null;
            try { if (File.Exists(savedMeta)) saved = Torrent.Load(savedMeta); } catch { }
            if (saved != null) { torrent = saved; PrepareTorrent(torrent, announce); }
            else
            {
                torrent = await FetchMagnetMetadataAsync(magnet, announce, savedMeta, ct).ConfigureAwait(false);
                PrepareTorrent(torrent, announce);
            }
        }
        else throw new FatalDownloadException("找不到这个种子任务的原始信息，请重新添加种子文件或更换链接。");

        ClientEngine? engine = null; TorrentManager? manager = null; bool stopped = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            engine = new ClientEngine(MakeEngineSettings(AppPaths.BtCacheDirectory, Math.Max(160, peers * 2), rate));
            var torrentSettings = MakeTorrentSettings(peers, rate);
            manager = await engine.AddAsync(torrent, stage, torrentSettings).ConfigureAwait(false);
            foreach (string tracker in manager.Torrent?.AnnounceUrls.SelectMany(t => t).Distinct() ?? Enumerable.Empty<string>())
            {
                if (tracker.StartsWith("udp://", StringComparison.OrdinalIgnoreCase) || tracker.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || tracker.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                { try { await manager.TrackerManager.AddTrackerAsync(new Uri(tracker)).ConfigureAwait(false); } catch { } }
            }
            await manager.StartAsync().ConfigureAwait(false);
            var meta = manager.Torrent ?? throw new FatalDownloadException("种子信息无法读取，请重新添加这个任务。");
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
            long lastBytes = -1; DateTime lastActivity = DateTime.UtcNow, preparingSince = DateTime.UtcNow;
            double displayedRate = 0; int quietTicks = 0;
            long lastHashedBytes = -1; DateTime lastHashProgress = DateTime.UtcNow;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(500, ct).ConfigureAwait(false);
                if (manager.State == TorrentState.Error) throw new TransientDownloadException("种子连接出现异常，进度已保留。");
                // 进度只在整块通过校验后跳变；速度读取引擎的实时接收速率，并做短暂平滑，单个采样抖动不会让界面瞬间掉回零速。
                double liveRate = Math.Max(0, engine.TotalDownloadRate);
                if (liveRate > 0)
                {
                    displayedRate = displayedRate <= 0 ? liveRate : displayedRate * 0.55 + liveRate * 0.45;
                    quietTicks = 0;
                }
                else
                {
                    quietTicks++;
                    displayedRate = quietTicks <= 4 ? displayedRate * 0.55 : 0;
                }
                task.SpeedBps = (long)Math.Round(Math.Max(0, displayedRate));
                // 真实数据已经恢复时，及时清掉上一次重试留下的红色错误和「连接中断」状态。
                if (task.SpeedBps > 0 && (task.RetryAttempt > 0 || task.Error != null)) { task.RetryAttempt = 0; task.Error = null; }
                double progress = Math.Clamp(manager.Progress, 0, 100);
                long bytes = Math.Min(meta.Size, (long)(meta.Size * (progress / 100.0)));
                if (bytes != lastBytes) { lastBytes = bytes; lastActivity = DateTime.UtcNow; }
                if (manager.State is TorrentState.Hashing or TorrentState.HashingPaused)
                {
                    // 恢复几个 GB 的分片可能需要很久；按校验进度是否继续来判断卡死，不设总时长上限。
                    if (bytes != lastHashedBytes) { lastHashedBytes = bytes; lastHashProgress = DateTime.UtcNow; }
                    if (DateTime.UtcNow - lastHashProgress > ValidationStallTimeout) throw new TransientDownloadException("校验已下载数据长时间没有进展，请稍后重试。进度已保留。");
                    lastActivity = DateTime.UtcNow;
                    task.IsPreparingStorage = true;
                }
                else if (manager.State is TorrentState.FetchingHashes or TorrentState.Metadata or TorrentState.Starting)
                {
                    if (DateTime.UtcNow - preparingSince > PreparationTimeout) throw new TransientDownloadException("准备下载文件的时间过长，仍未开始接收数据。进度已保留。");
                    lastActivity = DateTime.UtcNow;
                    task.IsPreparingStorage = true;
                }
                else if (manager.State == TorrentState.Downloading && task.SpeedBps > 0) task.IsPreparingStorage = false;
                task.TotalBytes = meta.Size; task.CompletedBytes = bytes;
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
            task.SpeedBps = 0; task.IsPreparingStorage = false;
            if (!stopped && manager != null) { try { await manager.StopAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { } }
            try { engine?.Dispose(); } catch { }
        }
    }

    static void PrepareTorrent(Torrent torrent, List<string>? announce)
    {
        // MonoTorrent 3.0.2：对磁力/混合元数据做 v2 哈希准备时可能永久停在 FetchingHashes，不分配文件也不下载。
        // 只保留它的 v1 信息哈希，使用成熟的 v1 分片校验；纯 v2 种子没有 v1，保持原样。
        try
        {
            var hashes = torrent.InfoHashes;
            if (hashes.V1 != null && (hashes.IsHybrid || hashes.V2 != null))
            {
                var prop = typeof(Torrent).GetProperty("InfoHashes", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                prop?.SetValue(torrent, InfoHashes.FromV1(hashes.V1));
            }
        }
        catch { /* 反射仅用于规避第三方库的 v2 准备问题；失败时退回默认路径，不阻止下载。 */ }
        if (announce is { Count: > 0 })
        {
            // 解析磁力链接得到的 Torrent 只保留少量 tr，补回全部追踪器。
            try
            {
                var prop = typeof(Torrent).GetProperty("AnnounceUrls", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                prop?.SetValue(torrent, new List<IList<string>> { announce.ToList() });
            }
            catch { }
        }
    }

    static async Task<Torrent> FetchMagnetMetadataAsync(MagnetLink magnet, IEnumerable<string> trackers, string savedMeta, CancellationToken ct)
    {
        string lookup = Path.Combine(AppPaths.BtCacheDirectory, "magnet-lookup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(lookup);
        TorrentManager? manager = null;
        try
        {
            using var engine = new ClientEngine(MakeEngineSettings(AppPaths.BtCacheDirectory, 60, 0));
            manager = await engine.AddAsync(magnet, lookup, MakeTorrentSettings(8, 0)).ConfigureAwait(false);
            foreach (string tracker in trackers) { try { await manager.TrackerManager.AddTrackerAsync(new Uri(tracker)).ConfigureAwait(false); } catch { } }
            await manager.StartAsync().ConfigureAwait(false);
            using var metaCts = CancellationTokenSource.CreateLinkedTokenSource(ct); metaCts.CancelAfter(MetadataTimeout);
            try
            {
                while (!manager.HasMetadata)
                {
                    if (manager.State == TorrentState.Error) throw new TransientDownloadException("种子连接出现异常。");
                    await Task.Delay(150, metaCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new TransientDownloadException("暂时没有获取到种子信息。可能没有可用节点，或网络暂时不通。"); }
            ct.ThrowIfCancellationRequested();
            if (manager.Torrent == null) throw new TransientDownloadException("暂时没有获取到种子信息。可能没有可用节点，或网络暂时不通。");
            string metadataPath = manager.MetadataPath;
            await manager.StopAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            manager = null;
            // 第一个引擎只负责取元数据；重新从磁盘读取完整的 .torrent，避免继续使用绑定在旧引擎上的内存对象。
            if (string.IsNullOrWhiteSpace(metadataPath) || !File.Exists(metadataPath)) throw new TransientDownloadException("暂时没有获取到种子信息。可能没有可用节点，或网络暂时不通。");
            Directory.CreateDirectory(Path.GetDirectoryName(savedMeta)!);
            string tmp = savedMeta + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.Copy(metadataPath, tmp, true);
            File.Move(tmp, savedMeta, true);
            return Torrent.Load(savedMeta);
        }
        finally
        {
            if (manager != null) { try { await manager.StopAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); } catch { } }
            try { if (Directory.Exists(lookup)) Directory.Delete(lookup, true); } catch { }
        }
    }
}

