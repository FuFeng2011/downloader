using System.Reflection;
using FufengNext.Models;
namespace FufengNext.Services;
public static class AppPaths
{
    public static string DataDirectory { get; } = Environment.GetEnvironmentVariable("FUFENG_DATA_DIR") is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FufengNext");
    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public static string TasksFile => Path.Combine(DataDirectory, "tasks.json");
    public static string NativeHostsDirectory => Path.Combine(DataDirectory, "NativeHosts");
    public static string InstalledExtensionDirectory => Path.Combine(DataDirectory, "BrowserExtension");
    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "FufengNext.exe");
    public static string AppDirectory => AppContext.BaseDirectory;
    public static string ExtensionDirectory => Path.Combine(AppDirectory, "browser-extension");
    public static string DefaultDownloadDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    public static string LegacyDownloadDirectory => Path.Combine(DefaultDownloadDirectory, "扶风下载器");
    public static string VersionDisplay { get; } = typeof(AppPaths).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "2.0.3";
    public static string VersionNumber => VersionDisplay.Split('-')[0];
    public static bool MigrateLegacyDownloadSettings(AppSettings settings)
    {
        bool legacyDir = string.Equals((settings.DownloadDirectory ?? "").TrimEnd('\\', '/'), LegacyDownloadDirectory.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(settings.DownloadDirectory) || legacyDir) settings.DownloadDirectory = DefaultDownloadDirectory;
        if (legacyDir) settings.AutoCategorize = true;
        return legacyDir;
    }
    public static void EnsureDataDirectory() => Directory.CreateDirectory(DataDirectory);
    public static string PartPath(DownloadTask t) => Path.Combine(t.SaveDirectory, t.FileName + "." + t.Id[..Math.Min(8, t.Id.Length)] + ".fufengpart");
    public static string HlsTempDirectory(DownloadTask t) => Path.Combine(t.SaveDirectory, ".fufeng-hls-" + t.Id[..Math.Min(12, t.Id.Length)]);
    public static string BtTempDirectory(DownloadTask t) => Path.Combine(t.SaveDirectory, ".fufeng-bt-" + t.Id[..Math.Min(12, t.Id.Length)]);
    public static string TorrentStoreDirectory => Path.Combine(DataDirectory, "torrents");
    public static string BtCacheDirectory => Path.Combine(DataDirectory, "peer-cache");
}

public static class JsonFiles
{
    static readonly System.Text.Json.JsonSerializerOptions Opt = CreateOptions();
    static System.Text.Json.JsonSerializerOptions CreateOptions()
    {
        var o = new System.Text.Json.JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        o.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
        return o;
    }
    public static T Load<T>(string path, Func<T> fallback) where T : class
    {
        try { if (!File.Exists(path)) return fallback(); var text = File.ReadAllText(path); return System.Text.Json.JsonSerializer.Deserialize<T>(text, Opt) ?? fallback(); }
        catch { try { if (File.Exists(path)) File.Copy(path, path + ".damaged.bak", true); } catch { } return fallback(); }
    }
    public static void Save<T>(string path, T value)
    {
        AppPaths.EnsureDataDirectory();
        var tmp = path + ".tmp";
        var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(value, Opt);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 16384, FileOptions.WriteThrough)) { fs.Write(bytes); fs.Flush(true); }
        File.Move(tmp, path, true);
    }
}
