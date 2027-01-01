using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using Wpf.Ui.Controls;

namespace FufengNext.Models;

public enum DownloadStatus { Queued, Downloading, Paused, Failed, Completed }
public enum DownloadKind { Http, Hls, BitTorrent }
public enum CompletionAction { None, OpenFile, OpenFolder, Shutdown }

public sealed class SegmentProgress
{
    public long Start { get; set; }
    public long End { get; set; }   // exclusive
    public long Done { get; set; }
}

public sealed class HlsSegment
{
    public string Url { get; set; } = "";
    public double Duration { get; set; }
    public int Index { get; set; }
}

public abstract class Bindable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    public void Notify(params string[] names) { foreach (var n in names) OnPropertyChanged(n); }
}

public sealed class DownloadTask : Bindable
{
    private string _id = Guid.NewGuid().ToString("N");
    private string _url = "";
    private string _fileName = "下载任务";
    private string _saveDirectory = "";
    private DownloadKind _kind = DownloadKind.Http;
    private DownloadStatus _status = DownloadStatus.Queued;
    private string? _error;
    private long _totalBytes;
    private long _completedBytes;
    private bool _supportsRange;
    private long _speedLimitBytesPerSec;
    private bool _isExpanded;
    private bool _isSelected;
    private DateTime? _deletedAt;
    private DateTime? _completedAt;
    private long _speedBps;
    private int _retryAttempt;
    private bool _isHlsPrepared;
    private string? _contentType;
    private bool _isIndeterminateOverride;
    private string? _ifRange;
    private string? _resolvedFileName;
    private bool _isPreparingStorage;

    public string Id { get => _id; set => Set(ref _id, value); }
    public string Url { get => _url; set { if (Set(ref _url, value)) Notify(nameof(UrlDisplay)); } }
    public string FileName { get => _fileName; set { if (Set(ref _fileName, value)) Notify(nameof(Icon), nameof(KindLabel), nameof(DetailLine), nameof(FileCategory)); } }
    public string SaveDirectory { get => _saveDirectory; set => Set(ref _saveDirectory, value); }
    public DownloadKind Kind { get => _kind; set { if (Set(ref _kind, value)) { Notify(nameof(KindLabel), nameof(Icon)); } } }
    public DownloadStatus Status { get => _status; set { if (Set(ref _status, value)) NotifyComputedForStatus(); } }
    public string? Error { get => _error; set { if (Set(ref _error, value)) Notify(nameof(DetailLine), nameof(HasError), nameof(ErrorDisplay)); } }
    public long TotalBytes { get => _totalBytes; set { if (Set(ref _totalBytes, value)) NotifyProgress(); } }
    public long CompletedBytes { get => Interlocked.Read(ref _completedBytes); set { var old = Interlocked.Exchange(ref _completedBytes, value); if (old != value) NotifyProgress(); } }
    public bool SupportsRange { get => _supportsRange; set => Set(ref _supportsRange, value); }
    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? CompletedAt { get => _completedAt; set { if (Set(ref _completedAt, value)) Notify(nameof(DetailLine)); } }
    public DateTime? DeletedAt { get => _deletedAt; set { if (Set(ref _deletedAt, value)) NotifyComputedForStatus(); } }
    public DateTime? StartedAt { get; set; }
    public List<SegmentProgress> Segments { get; set; } = new();
    public List<HlsSegment>? HlsSegments { get; set; }
    public List<int> HlsDone { get; set; } = new();
    [JsonIgnore] public System.Collections.Concurrent.ConcurrentDictionary<int, byte> HlsProgress { get; set; } = new();
    public string? HlsInitUrl { get; set; }
    public bool HlsEncrypted { get; set; }
    public bool AutoFileName { get; set; } = true;
    public bool UseAutoCategory { get; set; } = true;
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public string? IfRange { get; set; }
    public bool IsHlsPrepared { get => _isHlsPrepared; set => Set(ref _isHlsPrepared, value); }
    public string? ContentType { get => _contentType; set => Set(ref _contentType, value); }
    [JsonIgnore] public string? Cookie { get; set; }
    [JsonIgnore] public string? Referer { get; set; }
    public string? SourcePath { get; set; }
    public long SpeedLimitBytesPerSec { get => _speedLimitBytesPerSec; set { if (Set(ref _speedLimitBytesPerSec, value)) Notify(nameof(SpeedLimitDisplay)); } }
    public bool IsExpanded { get => _isExpanded; set => Set(ref _isExpanded, value); }
    [JsonIgnore] public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    [JsonIgnore] public long SpeedBps { get => _speedBps; set { if (Set(ref _speedBps, value)) Notify(nameof(SpeedDisplay), nameof(DetailLine)); } }
    [JsonIgnore] public int RetryAttempt { get => _retryAttempt; set { if (Set(ref _retryAttempt, value)) Notify(nameof(StatusDisplay), nameof(DetailLine)); } }
    [JsonIgnore] public bool IsPreparingStorage { get => _isPreparingStorage; set { if (Set(ref _isPreparingStorage, value)) Notify(nameof(StatusDisplay), nameof(DetailLine)); } }
    [JsonIgnore] public string? LastResolvedName { get => _resolvedFileName; set => _resolvedFileName = value; }
    [JsonIgnore] public bool IsInTrash => DeletedAt != null;
    [JsonIgnore] public bool FromBrowser { get; set; }
    [JsonIgnore] public string? UserAgent { get; set; }
    public string? AudioUrl { get; set; }
    [JsonIgnore] public string? AudioCookie { get; set; }
    [JsonIgnore] public bool IsActive => Status is DownloadStatus.Downloading or DownloadStatus.Queued;
    [JsonIgnore] public bool CanPause => DeletedAt == null && (Status == DownloadStatus.Downloading || Status == DownloadStatus.Queued);
    [JsonIgnore] public bool CanResume => DeletedAt == null && Status is DownloadStatus.Paused or DownloadStatus.Failed;
    [JsonIgnore] public bool IsCompleted => Status == DownloadStatus.Completed;
    [JsonIgnore] public bool IsNotInTrash => DeletedAt == null;
    [JsonIgnore] public bool CanPauseVisible => CanPause;
    [JsonIgnore] public bool CanResumeVisible => CanResume;
    [JsonIgnore] public bool ShowOpenFile => IsCompleted && DeletedAt == null;
    [JsonIgnore] public bool CanDeleteForever => DeletedAt != null && !IsActive;
    [JsonIgnore] public bool HasError => !string.IsNullOrWhiteSpace(Error);
    [JsonIgnore] public bool CanRestore => IsInTrash;
    [JsonIgnore] public bool IsIndeterminate => _isIndeterminateOverride || (Status == DownloadStatus.Downloading && TotalBytes <= 0);
    [JsonIgnore] public string KindLabel => Kind switch { DownloadKind.BitTorrent => (CompletedAt != null && !string.IsNullOrEmpty(_fileName) && Directory.Exists(Path.Combine(SaveDirectory, _fileName))) ? "BT 多文件" : "BT 种子", DownloadKind.Hls => "流媒体视频", _ => "网络文件" };
    [JsonIgnore] public string StatusDisplay => DeletedAt != null ? "已移入回收站" : Status switch
    {
        DownloadStatus.Queued => DeletedAt != null ? "已移入回收站" : "等待中",
        DownloadStatus.Downloading => RetryAttempt > 0 ? $"连接中断 · 重试 {RetryAttempt}/3" : (IsPreparingStorage ? "正在准备下载…" : (CompletedBytes == 0 ? "正在连接…" : "下载中")),
        DownloadStatus.Paused => "已暂停",
        DownloadStatus.Failed => "下载失败",
        DownloadStatus.Completed => "已完成",
        _ => ""
    };
    [JsonIgnore] public string DetailLine
    {
        get
        {
            if (Status == DownloadStatus.Completed)
            {
                var when = CompletedAt.HasValue ? $" · {CompletedAt:MM月dd日 HH:mm}" : "";
                return $"{Models.ByteText.Format(TotalBytes > 0 ? TotalBytes : CompletedBytes)}{when}";
            }
            if (Status == DownloadStatus.Failed) return string.IsNullOrWhiteSpace(Error) ? "可重试或更换下载链接" : Error;
            if (Status == DownloadStatus.Paused) return $"{Models.ByteText.Format(CompletedBytes)} / {FormatTotal()} · 已保存进度，可继续下载";
            if (Status == DownloadStatus.Queued) return TotalBytes > 0 ? $"共 {ByteText.Format(TotalBytes)} · 等待空闲下载位" : "等待空闲下载位";
            if (IsPreparingStorage && TotalBytes > 0)
            {
                if (CompletedBytes == 0) return $"共 {ByteText.Format(TotalBytes)} · 正在分配磁盘空间并准备文件…";
                return $"{ByteText.Format(CompletedBytes)} / {ByteText.Format(TotalBytes)} · 正在校验已下载的数据…";
            }
            var speed = SpeedBps > 0 ? $"{ByteText.Format(SpeedBps)}/秒" : (CompletedBytes > 0 ? "等待节点数据…" : "正在获取速度…");
            if (TotalBytes > 0)
            {
                var remain = SpeedBps > 0 ? TimeSpan.FromSeconds(Math.Max(0, TotalBytes - CompletedBytes) / (double)SpeedBps) : TimeSpan.Zero;
                var eta = remain > TimeSpan.Zero ? $" · 剩余约 {ByteText.Duration(remain)}" : "";
                return $"{ByteText.Format(CompletedBytes)} / {ByteText.Format(TotalBytes)}{eta} · {speed}";
            }
            return $"{ByteText.Format(CompletedBytes)} · {speed}";
        }
    }
    private string FormatTotal() => TotalBytes > 0 ? ByteText.Format(TotalBytes) : "大小待定";
    [JsonIgnore] public int ProgressPercent => TotalBytes > 0 ? (int)Math.Clamp(CompletedBytes * 100L / TotalBytes, 0, 100) : 0;
    [JsonIgnore] public string PercentDisplay => TotalBytes > 0 ? $"{ProgressPercent}%" : (CompletedBytes > 0 ? ByteText.Format(CompletedBytes) : "等待中");
    [JsonIgnore] public string SpeedDisplay => Status == DownloadStatus.Downloading ? (SpeedBps > 0 ? $"{ByteText.Format(SpeedBps)}/秒" : (CompletedBytes > 0 ? "等待数据" : "连接中")) : "";
    [JsonIgnore] public string ErrorDisplay => Error ?? "";
    [JsonIgnore] public string SpeedLimitDisplay => SpeedLimitBytesPerSec > 0 ? $"{ByteText.Format(SpeedLimitBytesPerSec)}/秒" : "不限速";
    [JsonIgnore] public string UrlDisplay => Url;
    [JsonIgnore] public string SavedLocationDisplay => string.IsNullOrEmpty(SaveDirectory) ? "未指定" : Path.Combine(SaveDirectory, FileName);
    [JsonIgnore] public string FileCategory => FileKinds.CategoryOf(FileName, Kind);
    [JsonIgnore] public SymbolRegular Icon => FileKinds.IconOf(FileName, Kind);
    [JsonIgnore] public string IconGlyph => Icon.ToString();

    public long AddProgress(long bytes) { if (bytes <= 0) return CompletedBytes; var v = Interlocked.Add(ref _completedBytes, bytes); return v; }
    public void TickProgress() => NotifyProgress();
    public void NotifyProgress() => Notify(nameof(ProgressPercent), nameof(PercentDisplay), nameof(DetailLine), nameof(SizeText), nameof(IsIndeterminate), nameof(StatusDisplay), nameof(KindLabel));
    [JsonIgnore] public string SizeText => ByteText.Format(CompletedBytes);
    public void NotifyComputedForStatus() => Notify(nameof(StatusDisplay), nameof(DetailLine), nameof(SpeedDisplay), nameof(CanPause), nameof(CanResume), nameof(IsActive), nameof(IsCompleted), nameof(IsIndeterminate), nameof(Icon), nameof(DetailLine), nameof(IsInTrash), nameof(IsNotInTrash), nameof(CanPauseVisible), nameof(CanResumeVisible), nameof(ShowOpenFile), nameof(CanDeleteForever), nameof(CanRestore));
    public void NotifyError() { Notify(nameof(HasError), nameof(DetailLine), nameof(StatusDisplay), nameof(ErrorDisplay)); OnPropertyChanged(nameof(Error)); }
    public void ResetForRestart() { CompletedBytes = 0; TotalBytes = 0; Segments.Clear(); HlsDone.Clear(); HlsProgress = new(); HlsSegments = null; IsHlsPrepared = false; HlsInitUrl = null; HlsEncrypted = false; ETag = null; LastModified = null; IfRange = null; SupportsRange = false; ContentType = null; LastResolvedName = null; Error = null; CompletedAt = null; StartedAt = null; SpeedBps = 0; RetryAttempt = 0; IsPreparingStorage = false; NotifyProgress(); NotifyAll(); }
    public void NotifyAll() { foreach (var p in typeof(DownloadTask).GetProperties().Where(p => p.GetIndexParameters().Length == 0)) OnPropertyChanged(p.Name); }
}

public static class ByteText
{
    public static string Format(long bytes)
    {
        if (bytes < 0) return "0 B";
        if (bytes < 1024) return bytes + " B";
        double v = bytes;
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        int i = 0; while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return i == 0 ? v.ToString("0") + " B" : v.ToString(v >= 100 ? "0.#" : "0.00") + " " + units[i];
    }
    public static string Duration(TimeSpan t)
    {
        if (t.TotalDays >= 1) return $"{(int)t.TotalDays} 天 {t.Hours} 小时";
        if (t.TotalHours >= 1) return $"{(int)t.TotalHours} 小时 {t.Minutes} 分";
        if (t.TotalMinutes >= 1) return $"{(int)t.TotalMinutes} 分 {t.Seconds} 秒";
        return $"{Math.Max(1, t.Seconds)} 秒";
    }
    public static bool IsValidFileName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 180 && name == FileSafe(name);
    public static string FileSafe(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "未命名文件";
        var s = name.Trim(); foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_');
        s = s.TrimEnd('.', ' '); if (s.Length == 0) return "未命名文件";
        if (s.Length > 180) { var ext = Path.GetExtension(s); if (ext.Length is > 0 and <= 48) s = s[..(180 - ext.Length)].TrimEnd('.', ' ') + ext; else s = s[..180].TrimEnd('.', ' '); }
        if (s.Length == 0) return "未命名文件";
        var dot = s.IndexOf('.'); var stem = (dot < 0 ? s : s[..dot]).TrimEnd(' ').ToUpperInvariant();
        bool reserved = stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && stem[3] is >= '1' and <= '9');
        if (reserved) s = "_" + s;
        return s;
    }
}

public static class FileKinds
{
    static readonly Dictionary<string, string> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        [".mp4"]="Video",[".mkv"]="Video",[".avi"]="Video",[".mov"]="Video",[".wmv"]="Video",[".flv"]="Video",[".webm"]="Video",[".m4v"]="Video",[".ts"]="Video",[".rmvb"]="Video",[".mpg"]="Video",[".mpeg"]="Video",[".3gp"]="Video",
        [".mp3"]="Music",[".flac"]="Music",[".wav"]="Music",[".aac"]="Music",[".ogg"]="Music",[".m4a"]="Music",[".wma"]="Music",[".opus"]="Music",[".ape"]="Music",[".mid"]="Music",
        [".jpg"]="Images",[".jpeg"]="Images",[".png"]="Images",[".gif"]="Images",[".webp"]="Images",[".bmp"]="Images",[".svg"]="Images",[".ico"]="Images",[".tif"]="Images",[".tiff"]="Images",[".heic"]="Images",[".avif"]="Images",
        [".pdf"]="Documents",[".doc"]="Documents",[".docx"]="Documents",[".xls"]="Documents",[".xlsx"]="Documents",[".ppt"]="Documents",[".pptx"]="Documents",[".txt"]="Documents",[".md"]="Documents",[".rtf"]="Documents",[".csv"]="Documents",[".epub"]="Documents",[".mobi"]="Documents",[".wps"]="Documents",[".odt"]="Documents",
        [".exe"]="Programs",[".msi"]="Programs",[".apk"]="Programs",[".ipa"]="Programs",[".dmg"]="Programs",[".pkg"]="Programs",[".deb"]="Programs",[".rpm"]="Programs",[".appx"]="Programs",[".msix"]="Programs",[".bat"]="Programs",[".cmd"]="Programs",[".jar"]="Programs",[".iso"]="Programs",
        [".zip"]="Compressed",[".rar"]="Compressed",[".7z"]="Compressed",[".tar"]="Compressed",[".gz"]="Compressed",[".bz2"]="Compressed",[".xz"]="Compressed",[".tgz"]="Compressed",[".zipx"]="Compressed",[".cab"]="Compressed",[".lz4"]="Compressed",[".zst"]="Compressed"
    };
    static readonly Dictionary<string, string> ContentTypeMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["video/mp4"]=".mp4",["video/x-m4v"]=".m4v",["video/webm"]=".webm",["video/x-matroska"]=".mkv",["video/quicktime"]=".mov",["video/x-flv"]=".flv",["video/x-msvideo"]=".avi",["video/x-ms-wmv"]=".wmv",["video/mp2t"]=".ts",["video/mpeg"]=".mpg",["video/3gpp"]=".3gp",["video/ogg"]=".ogv",
        ["audio/mpeg"]=".mp3",["audio/mp3"]=".mp3",["audio/mp4"]=".m4a",["audio/x-m4a"]=".m4a",["audio/aac"]=".aac",["audio/x-aac"]=".aac",["audio/flac"]=".flac",["audio/x-flac"]=".flac",["audio/wav"]=".wav",["audio/x-wav"]=".wav",["audio/ogg"]=".ogg",["audio/opus"]=".opus",["audio/x-ms-wma"]=".wma",
        ["image/jpeg"]=".jpg",["image/jpg"]=".jpg",["image/png"]=".png",["image/gif"]=".gif",["image/webp"]=".webp",["image/bmp"]=".bmp",["image/svg+xml"]=".svg",["image/avif"]=".avif",["image/heic"]=".heic",["image/tiff"]=".tif",["image/x-icon"]=".ico",["image/vnd.microsoft.icon"]=".ico",
        ["application/pdf"]=".pdf",["application/zip"]=".zip",["application/x-zip-compressed"]=".zip",["application/x-rar-compressed"]=".rar",["application/vnd.rar"]=".rar",["application/x-7z-compressed"]=".7z",["application/gzip"]=".gz",["application/x-tar"]=".tar",["application/x-bzip2"]=".bz2",["application/x-xz"]=".xz",["application/x-iso9660-image"]=".iso",
        ["application/vnd.android.package-archive"]=".apk",["application/x-msdownload"]=".exe",["application/x-msdos-program"]=".exe",["application/x-dosexec"]=".exe",["application/vnd.microsoft.portable-executable"]=".exe",["application/x-msi"]=".msi",["application/x-ms-installer"]=".msi",["application/vnd.ms-msi"]=".msi",["application/msword"]=".doc",["application/vnd.openxmlformats-officedocument.wordprocessingml.document"]=".docx",["application/vnd.ms-excel"]=".xls",["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"]=".xlsx",["application/vnd.ms-powerpoint"]=".ppt",["application/vnd.openxmlformats-officedocument.presentationml.presentation"]=".pptx",["application/epub+zip"]=".epub",
        ["text/plain"]=".txt",["text/html"]=".html",["text/css"]=".css",["text/javascript"]=".js",["application/javascript"]=".js",["application/json"]=".json",["application/xml"]=".xml",["text/xml"]=".xml"
    };
    public static string ExtensionForContentType(string? contentType)
    {
        string type = (contentType ?? "").Split(';')[0].Trim().ToLowerInvariant();
        return ContentTypeMap.TryGetValue(type, out var ext) ? ext : "";
    }
    public static string ExtensionFromFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> head = stackalloc byte[4096];
            int n = stream.ReadAtLeast(head, head.Length, false);
            if (n < 4) return "";
            var b = head[..n];
            if (b[0] == 0x4D && b[1] == 0x5A) return ".exe";
            if (b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46) return ".pdf";
            if (n >= 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return ".png";
            if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
            if (b[..4].SequenceEqual("GIF8"u8)) return ".gif";
            if (n >= 12 && b[..4].SequenceEqual("RIFF"u8))
            {
                if (b[8..12].SequenceEqual("WEBP"u8)) return ".webp";
                if (b[8..12].SequenceEqual("WAVE"u8)) return ".wav";
                if (b[8..12].SequenceEqual("AVI "u8)) return ".avi";
            }
            if (n >= 12 && b[4..8].SequenceEqual("ftyp"u8))
            {
                if (b[8..12].SequenceEqual("qt  "u8)) return ".mov";
                if (b[8..12].SequenceEqual("M4A "u8) || b[8..12].SequenceEqual("M4B "u8)) return ".m4a";
                return ".mp4";
            }
            if (b[..4].SequenceEqual("OggS"u8)) return ".ogg";
            if (b[..4].SequenceEqual("fLaC"u8)) return ".flac";
            if (b[..3].SequenceEqual("ID3"u8)) return ".mp3";
            if (b[..3].SequenceEqual("FLV"u8)) return ".flv";
            if (b[..4].SequenceEqual(new byte[] { 0x1A, 0x45, 0xDF, 0xA3 })) return ".mkv";
            if (b[..2].SequenceEqual("PK"u8)) return ".zip";
            if (b[..4].SequenceEqual("Rar!"u8)) return ".rar";
            if (n >= 6 && b[..6].SequenceEqual(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C })) return ".7z";
            if (b[0] == 0x1F && b[1] == 0x8B) return ".gz";
        }
        catch { }
        return "";
    }
    public static string CategoryOf(string fileName, DownloadKind kind = DownloadKind.Http)
    {
        if (kind == DownloadKind.BitTorrent) return "Video";
        return Map.TryGetValue(Path.GetExtension(fileName), out var c) ? c : "";
    }
    public static SymbolRegular IconOf(string fileName, DownloadKind kind)
    {
        if (kind == DownloadKind.BitTorrent) return SymbolRegular.Cube24;
        return CategoryOf(fileName) switch { "Video" => SymbolRegular.Video24, "Music" => SymbolRegular.MusicNote224, "Images" => SymbolRegular.Image24, "Documents" => SymbolRegular.DocumentText24, "Programs" => SymbolRegular.Apps24, "Compressed" => SymbolRegular.Archive24, _ => SymbolRegular.Document24 };
    }
    public static string CategoryDisplay(string category) => category switch { "Video" => "视频", "Music" => "音乐", "Images" => "图片", "Documents" => "文档", "Programs" => "程序", "Compressed" => "压缩包", _ => "其他文件" };
}

public sealed class AppSettings
{
    public string DownloadDirectory { get; set; } = "";
    public int MaxConcurrentTasks { get; set; } = 3;
    public int MaxConnectionsPerTask { get; set; } = 8;
    // BT 需要同时保留较多候选节点，单节点掉线时才不会整条链路归零；HTTP 仍用上面的每任务连接数。
    public int BtMaxConnections { get; set; } = 64;
    public long GlobalLimitBytesPerSec { get; set; } = 0;
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool AutoCategorize { get; set; } = true;
    public bool ClipboardWatch { get; set; } = false;
    public bool AutoStart { get; set; } = false;
    public CompletionAction CompletionAction { get; set; } = CompletionAction.None;
    public int TrashRetentionDays { get; set; } = 7;
    public bool BrowserTakeoverEnabled { get; set; } = false;
    public bool BrowserConfirmBeforeDownload { get; set; } = true;
    public bool BrowserNotifications { get; set; } = true;
    public bool ShowFloatingButton { get; set; } = true;
    public bool TrayNotificationEnabled { get; set; } = true;
    public bool TouchMode { get; set; } = false;
    public bool TouchModeDetected { get; set; } = false;
    public bool FirstRun { get; set; } = true;
    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}