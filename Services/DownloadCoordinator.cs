using System.Diagnostics;
using System.IO;
using FufengNext.Models;

namespace FufengNext.Services;

public sealed class DownloadCoordinator : IDisposable
{
    sealed class ActiveRun { public CancellationTokenSource Cts { get; } = new(); public Task Worker { get; set; } = Task.CompletedTask; }
    readonly object _gate = new();
    readonly List<DownloadTask> _tasks = new();
    readonly Dictionary<string, ActiveRun> _runs = new();
    readonly HashSet<string> _purged = new();
    // id -> new URL; a null value means restart with the existing address. Applied only after the old worker has exited.
    readonly Dictionary<string, string?> _pendingReset = new();
    readonly Dictionary<string, (long bytes, long ticks)> _lastSample = new();
    readonly BandwidthGovernor _governor = new();
    readonly DownloadEngine _engine;
    readonly System.Threading.Timer _ticker;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    long _lastTick; long _lastSave; DateTime _lastCleanup = DateTime.Now; bool _disposed; string? _lastNotice;
    public AppSettings Settings { get; private set; }
    public event Action<DownloadTask, bool>? Finished;
    public event Action<string>? Notice;
    public string? StorageWarning { get; private set; }

    public DownloadCoordinator(AppSettings settings)
    {
        Settings = settings.Clone();
        _engine = new DownloadEngine(_governor);
        _tasks = JsonFiles.Load(AppPaths.TasksFile, () => new List<DownloadTask>());
        bool recovered = false, migrated = false;
        foreach (var t in _tasks)
        {
            if (t.Status == DownloadStatus.Downloading) { t.Status = DownloadStatus.Queued; recovered = true; }
            t.SpeedBps = 0; if (t.Status != DownloadStatus.Completed) t.RetryAttempt = 0; t.Error = t.Status == DownloadStatus.Failed ? t.Error : null;
            if (t.DeletedAt == null && t.Status != DownloadStatus.Completed && Directory.Exists(t.SaveDirectory) == false) Directory.CreateDirectory(t.SaveDirectory);
            if (t.Status == DownloadStatus.Completed && t.Kind == DownloadKind.Http && string.IsNullOrEmpty(Path.GetExtension(t.FileName)))
            {
                string oldPath = Path.Combine(t.SaveDirectory, t.FileName);
                string inferred = FileKinds.ExtensionForContentType(t.ContentType);
                if (inferred.Length == 0 && File.Exists(oldPath)) inferred = FileKinds.ExtensionFromFile(oldPath);
                if (inferred.Length > 0)
                {
                    string renamed = ByteText.FileSafe(t.FileName + inferred);
                    try
                    {
                        string newPath = Path.Combine(t.SaveDirectory, renamed);
                        if (File.Exists(oldPath) && !File.Exists(newPath)) { File.Move(oldPath, newPath); t.FileName = renamed; migrated = true; }
                        else if (!File.Exists(oldPath) && File.Exists(newPath)) { t.FileName = renamed; migrated = true; }
                    }
                    catch { /* The old file stays untouched if another program is using it. */ }
                }
            }
        }
        if (string.IsNullOrWhiteSpace(Settings.DownloadDirectory)) Settings.DownloadDirectory = AppPaths.DefaultDownloadDirectory;
        _lastTick = _clock.ElapsedTicks; _lastSave = _lastTick;
        if (recovered || migrated) SaveSafe();
        CleanupExpiredTrash();
        _ticker = new System.Threading.Timer(_ => Tick(), null, 400, 400);
    }

    public void Start() { Pump(); }
    public List<DownloadTask> Snapshot() { lock (_gate) return _tasks.ToList(); }
    public int ActiveCount { get { lock (_gate) return _runs.Values.Count; } }

    public void UpdateSettings(AppSettings settings)
    {
        string warning = "";
        lock (_gate)
        {
            Settings = settings.Clone();
            try { JsonFiles.Save(AppPaths.SettingsFile, Settings); } catch { warning = "暂时无法保存设置，请检查本地数据目录的写入权限。"; }
        }
        SaveSafe(); if (warning.Length > 0) Notice?.Invoke(warning); Pump();
    }
    public void NotifySettingsChanged() { SaveSafe(); Pump(); }

    public DownloadTask? Add(DownloadTask task, bool start = true)
    {
        lock (_gate)
        {
            if (task.DeletedAt != null) task.DeletedAt = null;
            if (task.Status == DownloadStatus.Completed) task.Status = DownloadStatus.Queued;
            if (string.IsNullOrWhiteSpace(task.SaveDirectory)) task.SaveDirectory = Settings.DownloadDirectory;
            if (string.IsNullOrWhiteSpace(task.FileName)) task.FileName = "下载任务";
            task.CreatedAt = DateTime.Now;
            _tasks.Add(task); SaveSafe();
        }
        if (start) Pump();
        return task;
    }

    public DownloadTask AddUrl(string url, string? fileName = null, string? saveDirectory = null, string? referer = null, string? cookie = null, bool start = true, string? userAgent = null, bool fromBrowser = false, string? audioUrl = null, string? audioCookie = null)
    {
        url = url.Trim();
        var task = new DownloadTask { Url = url, SaveDirectory = string.IsNullOrWhiteSpace(saveDirectory) ? Settings.DownloadDirectory : saveDirectory!, Referer = referer, Cookie = cookie, UserAgent = userAgent, FromBrowser = fromBrowser, AudioUrl = audioUrl, AudioCookie = audioCookie };
        if (!string.IsNullOrWhiteSpace(fileName)) { task.FileName = ByteText.FileSafe(fileName); task.AutoFileName = fromBrowser; }
        else { var derived = DeriveName(url); if (!string.IsNullOrWhiteSpace(derived)) task.FileName = derived; }
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            if (!MonoTorrent.MagnetLink.TryParse(url, out _)) throw new FatalDownloadException("磁力链接格式不正确，请检查后重试。");
            task.Kind = DownloadKind.BitTorrent; task.FileName = "磁力链接任务"; task.AutoFileName = true;
        }
        else if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase)) { var name = Path.GetFileName(uri.AbsolutePath); task.Kind = DownloadKind.Hls; task.FileName = string.IsNullOrWhiteSpace(name) ? "视频" : name; task.AutoFileName = true; }
        return Add(task, start);
    }
    static string? DeriveName(string url)
    {
        try { if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") { var n = Uri.UnescapeDataString(Path.GetFileName(u.AbsolutePath)); if (!string.IsNullOrWhiteSpace(n)) return ByteText.FileSafe(n); } } catch { }
        return null;
    }

    public void Pause(DownloadTask task)
    {
        lock (_gate)
        {
            if (task.Status is not (DownloadStatus.Downloading or DownloadStatus.Queued)) return;
            task.Status = DownloadStatus.Paused; task.SpeedBps = 0; task.Error = null;
            if (_runs.TryGetValue(task.Id, out var run)) run.Cts.Cancel();
            SaveSafe();
        }
        Pump();
    }
    public void PauseAll() { List<DownloadTask> list; lock (_gate) list = _tasks.Where(t => t.DeletedAt == null).ToList(); foreach (var t in list) Pause(t); }
    public void Resume(DownloadTask task)
    {
        lock (_gate)
        {
            if (task.Status is not (DownloadStatus.Paused or DownloadStatus.Failed)) return;
            task.Error = null; task.RetryAttempt = 0; task.Status = DownloadStatus.Queued; SaveSafe();
        }
        Pump();
    }
    public void ResumeAll() { List<DownloadTask> list; lock (_gate) list = _tasks.Where(t => t.DeletedAt == null && t.Status is DownloadStatus.Paused or DownloadStatus.Failed).ToList(); foreach (var t in list) Resume(t); }

    public void Restart(DownloadTask task)
    {
        lock (_gate)
        {
            if (_runs.TryGetValue(task.Id, out var run)) { _pendingReset[task.Id] = null; run.Cts.Cancel(); return; }
            DeleteTemporaryFiles(task);
            task.ResetForRestart(); task.Status = DownloadStatus.Queued; task.DeletedAt = null; SaveSafe();
        }
        Pump();
    }

    void DeleteTemporaryFiles(DownloadTask task)
    {
        foreach (var path in new[] { AppPaths.PartPath(task), AppPaths.HlsTempDirectory(task), AppPaths.BtTempDirectory(task) })
        {
            try { if (File.Exists(path)) File.Delete(path); else if (Directory.Exists(path)) Directory.Delete(path, true); } catch { }
        }
    }

    static void ValidateAddress(string url)
    {
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
        {
            if (!MonoTorrent.MagnetLink.TryParse(url, out _)) throw new FatalDownloadException("磁力链接格式不正确，请检查后重试。"); return;
        }
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) throw new FatalDownloadException("新的下载链接格式不正确，请使用以 http、https 或 magnet 开头的链接。");
    }

    static void ApplyLink(DownloadTask task, string url)
    {
        task.Url = url; task.SourcePath = null;
        if (url.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) { task.Kind = DownloadKind.BitTorrent; task.FileName = "磁力链接任务"; task.AutoFileName = true; return; }
        var uri = new Uri(url); var path = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
        task.Kind = uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ? DownloadKind.Hls : DownloadKind.Http;
        task.FileName = string.IsNullOrWhiteSpace(path) ? (task.Kind == DownloadKind.Hls ? "视频" : "下载任务") : ByteText.FileSafe(path); task.AutoFileName = true;
    }

    public void ReplaceLink(DownloadTask task, string url)
    {
        url = url.Trim(); ValidateAddress(url);
        bool running;
        lock (_gate)
        {
            running = _runs.TryGetValue(task.Id, out var run);
            if (running) { _pendingReset[task.Id] = url; run!.Cts.Cancel(); }
            else { DeleteTemporaryFiles(task); ApplyLink(task, url); task.ResetForRestart(); task.Status = DownloadStatus.Queued; task.DeletedAt = null; SaveSafe(); }
        }
        if (!running) Pump();
    }

    public DownloadTask AddTorrentFile(string file, string? saveDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) throw new FatalDownloadException("找不到这个种子文件，它可能已被移动或删除。");
        MonoTorrent.Torrent torrent;
        try
        {
            var info = new FileInfo(file); if (info.Length <= 0 || info.Length > 32 * 1024 * 1024) throw new InvalidDataException();
            torrent = MonoTorrent.Torrent.Load(file);
        }
        catch { throw new FatalDownloadException("这个种子文件已损坏或格式不正确，无法读取。"); }
        if (torrent.Files == null || torrent.Files.Count == 0) throw new FatalDownloadException("这个种子文件里没有可下载的文件。");
        string id = Guid.NewGuid().ToString("N"); string stored = Path.Combine(AppPaths.TorrentStoreDirectory, id + ".torrent");
        try { Directory.CreateDirectory(AppPaths.TorrentStoreDirectory); File.Copy(file, stored, true); }
        catch { throw new FatalDownloadException("无法保存种子信息，请检查本地数据目录的写入权限。"); }
        var task = new DownloadTask { Id = id, Url = "torrent://" + id, SourcePath = stored, Kind = DownloadKind.BitTorrent, FileName = ByteText.FileSafe(string.IsNullOrWhiteSpace(torrent.Name) ? "种子任务" : torrent.Name), SaveDirectory = string.IsNullOrWhiteSpace(saveDirectory) ? Settings.DownloadDirectory : saveDirectory!, TotalBytes = torrent.Size, AutoFileName = false, UseAutoCategory = false };
        return Add(task);
    }

    public void MoveToTrash(DownloadTask task)
    {
        lock (_gate)
        {
            if (task.DeletedAt != null) return;
            _pendingReset.Remove(task.Id);
            if (_runs.TryGetValue(task.Id, out var run)) { if (task.Status == DownloadStatus.Downloading) task.Status = DownloadStatus.Paused; run.Cts.Cancel(); }
            if (task.Status == DownloadStatus.Queued) task.Status = DownloadStatus.Paused;
            task.DeletedAt = DateTime.Now; task.SpeedBps = 0; task.Error = null; SaveSafe();
        }
        Pump();
    }
    public void Restore(DownloadTask task)
    {
        lock (_gate)
        {
            task.DeletedAt = null;
            if (task.Status == DownloadStatus.Paused && task.CompletedBytes > 0) { /* remains paused for the user to resume */ }
            SaveSafe();
        }
        Pump();
    }

    public string? DeleteForever(DownloadTask task, bool deleteFile)
    {
        string? error = null; bool wasActive;
        lock (_gate)
        {
            wasActive = _runs.ContainsKey(task.Id);
            _pendingReset.Remove(task.Id);
            if (wasActive) { _purged.Add(task.Id); _runs[task.Id].Cts.Cancel(); task.SpeedBps = 0; }
            _tasks.Remove(task); SaveSafe();
            if (!wasActive) DeleteAssociatedFiles(task, deleteFile, out error);
            else if (deleteFile && task.Status == DownloadStatus.Completed) DeleteAssociatedFiles(task, true, out error);
        }
        Pump(); return error;
    }
    void DeleteAssociatedFiles(DownloadTask task, bool deleteFile, out string? error)
    {
        error = null;
        try { string part = AppPaths.PartPath(task); if (File.Exists(part)) File.Delete(part); } catch (Exception ex) { error = DownloadErrors.Describe(ex); }
        try { string tmp = AppPaths.HlsTempDirectory(task); if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        try { string bt = AppPaths.BtTempDirectory(task); if (Directory.Exists(bt)) Directory.Delete(bt, true); } catch { }
        if (deleteFile && task.Status == DownloadStatus.Completed)
        {
            try
            {
                string path = Path.Combine(task.SaveDirectory, task.FileName);
                if (File.Exists(path)) File.Delete(path); else if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch (Exception ex) { error = "无法删除原文件，可能正在被其他程序使用。" + " " + DownloadErrors.Describe(ex); }
        }
    }
    public void CleanupExpiredTrash()
    {
        int days = Math.Clamp(Settings.TrashRetentionDays, 1, 3650);
        lock (_gate)
        {
            var expired = _tasks.Where(t => t.DeletedAt != null && t.DeletedAt.Value < DateTime.Now.AddDays(-days) && !_runs.ContainsKey(t.Id)).ToList();
            foreach (var t in expired) _tasks.Remove(t);
            if (expired.Count > 0) SaveSafe();
        }
    }

    public void SetTaskLimit(DownloadTask task, long bytesPerSecond) { task.SpeedLimitBytesPerSec = Math.Max(0, bytesPerSecond); SaveSafe(); }

    void Pump()
    {
        lock (_gate)
        {
            if (_disposed) return;
            int limit = Math.Clamp(Settings.MaxConcurrentTasks, 1, 32);
            foreach (var t in _tasks)
            {
                if (_runs.Count >= limit) break;
                if (t.DeletedAt != null || t.Status != DownloadStatus.Queued || _runs.ContainsKey(t.Id)) continue;
                try { Directory.CreateDirectory(t.SaveDirectory); } catch { /* surfaced by the engine with a Chinese explanation */ }
                t.Status = DownloadStatus.Downloading; t.Error = null; t.SpeedBps = 0;
                if (t.RetryAttempt == 0) t.Notify(nameof(DownloadTask.StatusDisplay), nameof(DownloadTask.DetailLine));
                var run = new ActiveRun(); _runs[t.Id] = run; _lastSample[t.Id] = (t.CompletedBytes, _clock.ElapsedTicks);
                run.Worker = Task.Run(() => RunTaskAsync(t, run));
            }
        }
    }

    async Task RunTaskAsync(DownloadTask task, ActiveRun run)
    {
        try
        {
            while (true)
            {
                try
                {
                    string part;
                    if (task.Kind == DownloadKind.BitTorrent) part = await BtDownloader.DownloadAsync(task, Settings, run.Cts.Token).ConfigureAwait(false);
                    else part = await _engine.RunAsync(task, Settings, run.Cts.Token).ConfigureAwait(false);
                    run.Cts.Token.ThrowIfCancellationRequested();
                    if (task.Kind == DownloadKind.BitTorrent) FinalizeBtCompleted(task, part); else FinalizeCompleted(task, part);
                    Finished?.Invoke(task, true);
                    return;
                }
                catch (OperationCanceledException) when (run.Cts.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    if (run.Cts.IsCancellationRequested) return;
                    bool transient = DownloadErrors.IsTransient(ex);
                    if (transient && task.RetryAttempt < 3)
                    {
                        task.RetryAttempt++; task.Error = ex is TransientDownloadException ? ex.Message : DownloadErrors.Describe(ex); task.NotifyError(); SaveSafe();
                        try { await Task.Delay(TimeSpan.FromSeconds(task.RetryAttempt == 1 ? 1.5 : task.RetryAttempt * 2), run.Cts.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                        continue;
                    }
                    task.Error = DownloadErrors.Describe(ex); task.Status = DownloadStatus.Failed; task.SpeedBps = 0; task.NotifyError();
                    SaveSafe(); Finished?.Invoke(task, false); return;
                }
            }
        }
        finally
        {
            bool cleanup = false; bool reset = false; string? newLink = null;
            lock (_gate)
            {
                _runs.Remove(task.Id); _lastSample.Remove(task.Id); if (_purged.Remove(task.Id)) cleanup = true;
                if (_pendingReset.Remove(task.Id, out newLink)) reset = true;
            }
            if (cleanup) { DeleteAssociatedFiles(task, false, out _); }
            else if (reset)
            {
                DeleteTemporaryFiles(task);
                if (newLink != null) ApplyLink(task, newLink);
                task.ResetForRestart(); task.Status = DownloadStatus.Queued; task.DeletedAt = null; task.Error = null; SaveSafe();
            }
            if (!_disposed) Pump();
        }
    }

    void FinalizeCompleted(DownloadTask task, string part)
    {
        if (!File.Exists(part)) throw new IOException("下载完成但找不到临时文件。");
        if (task.Kind == DownloadKind.Http && string.IsNullOrEmpty(Path.GetExtension(task.FileName)))
        {
            string ext = FileKinds.ExtensionForContentType(task.ContentType);
            if (ext.Length == 0) ext = FileKinds.ExtensionFromFile(part);
            if (ext.Length == 0) ext = ".bin";
            task.FileName = ByteText.FileSafe(task.FileName + ext);
        }
        string dir = task.SaveDirectory;
        if (Settings.AutoCategorize && task.UseAutoCategory && task.Kind != DownloadKind.BitTorrent)
        {
            string cat = FileKinds.CategoryOf(task.FileName, task.Kind);
            if (!string.IsNullOrEmpty(cat)) { dir = Path.Combine(dir, cat); Directory.CreateDirectory(dir); }
        }
        string final = UniquePath(dir, task.FileName);
        File.Move(part, final);
        task.SaveDirectory = dir; task.FileName = Path.GetFileName(final); task.AutoFileName = false;
        long len = new FileInfo(final).Length; task.TotalBytes = len; task.CompletedBytes = len; task.Status = DownloadStatus.Completed; task.CompletedAt = DateTime.Now; task.Error = null; task.SpeedBps = 0;
        task.NotifyAll(); SaveSafe();
    }
    static string UniquePath(string dir, string name)
    {
        string safe = ByteText.FileSafe(name); string candidate = Path.Combine(dir, safe); if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        string stem = Path.GetFileNameWithoutExtension(safe); string ext = Path.GetExtension(safe);
        for (int i = 1; i < 100000; i++) { candidate = Path.Combine(dir, $"{stem} ({i}){ext}"); if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate; }
        throw new IOException("同名文件过多，无法保存。");
    }

    void FinalizeBtCompleted(DownloadTask task, string stage)
    {
        if (!Directory.Exists(stage)) throw new IOException("下载完成但找不到临时文件。");
        string dir = task.SaveDirectory; Directory.CreateDirectory(dir);
        string[] topFiles = Directory.GetFiles(stage); string[] topDirs = Directory.GetDirectories(stage);
        if (topFiles.Length == 0 && topDirs.Length == 0) throw new IOException("种子内容为空，无法完成下载。");
        string final; long length;
        if (topFiles.Length == 1 && topDirs.Length == 0)
        {
            final = UniquePath(dir, task.FileName); File.Move(topFiles[0], final); length = new FileInfo(final).Length;
            try { Directory.Delete(stage, true); } catch { }
        }
        else
        {
            final = UniquePath(dir, task.FileName); Directory.Move(stage, final);
            length = Directory.EnumerateFiles(final, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        }
        task.SaveDirectory = dir; task.FileName = Path.GetFileName(final); task.AutoFileName = false; task.TotalBytes = length; task.CompletedBytes = length; task.Status = DownloadStatus.Completed; task.CompletedAt = DateTime.Now; task.Error = null; task.SpeedBps = 0;
        task.NotifyAll(); SaveSafe();
    }

    void Tick()
    {
        if (_disposed) return;
        try
        {
            bool active = false; bool save = false; long now = _clock.ElapsedTicks; double dt = (now - _lastTick) / (double)Stopwatch.Frequency; _lastTick = now;
            lock (_gate)
            {
                foreach (var kv in _runs.ToArray())
                {
                    var t = _tasks.FirstOrDefault(x => x.Id == kv.Key); if (t == null) continue;
                    if (t.Status != DownloadStatus.Downloading) { t.SpeedBps = 0; continue; }
                    long bytes = t.CompletedBytes; active = true;
                    // BT 的进度按整块校验后跳变，速度由传输引擎用实时接收速率写入；这里不能按块间差值覆盖成 0。
                    if (t.Kind == DownloadKind.BitTorrent) { _lastSample[t.Id] = (bytes, now); t.TickProgress(); continue; }
                    if (_lastSample.TryGetValue(t.Id, out var prev))
                    {
                        double elapsed = (now - prev.ticks) / (double)Stopwatch.Frequency; long delta = bytes - prev.bytes; t.SpeedBps = elapsed > 0.05 && delta >= 0 ? (long)(delta / elapsed) : 0;
                    }
                    _lastSample[t.Id] = (bytes, now); t.TickProgress();
                }
                if (active && (now - _lastSave) / (double)Stopwatch.Frequency >= 1.0) { SyncHlsProgress(); save = true; _lastSave = now; }
                if ((DateTime.Now - _lastCleanup).TotalMinutes > 10) { _lastCleanup = DateTime.Now; CleanupExpiredTrash(); }
            }
            if (save) SaveSafe();
        }
        catch { }
    }
    void SyncHlsProgress() { foreach (var t in _tasks) if (t.HlsProgress != null && t.Kind == DownloadKind.Hls) { var keys = t.HlsProgress.Keys.OrderBy(x => x).ToList(); t.HlsDone = keys; } }

    void SaveSafe()
    {
        string? warning = null;
        try { lock (_gate) { JsonFiles.Save(AppPaths.TasksFile, _tasks); StorageWarning = null; } }
        catch { warning = "暂时无法保存任务记录，请检查磁盘空间和本软件的本地数据目录权限。"; if (StorageWarning != warning) { StorageWarning = warning; try { Notice?.Invoke(warning); } catch { } } }
    }

    public void ShutdownAndSave()
    {
        lock (_gate)
        {
            if (_disposed) return; _disposed = true;
            foreach (var kv in _runs.ToArray())
            {
                var t = _tasks.FirstOrDefault(x => x.Id == kv.Key); if (t != null && t.Status == DownloadStatus.Downloading) { t.Status = DownloadStatus.Queued; t.SpeedBps = 0; }
                try { kv.Value.Cts.Cancel(); } catch { }
            }
            try { SyncHlsProgress(); JsonFiles.Save(AppPaths.TasksFile, _tasks); } catch { }
        }
        try { _ticker.Dispose(); } catch { }
    }
    public void Dispose() { ShutdownAndSave(); }
}