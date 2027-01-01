using System.Text.Json;
using System.Diagnostics;
using Microsoft.Win32;

namespace FufengNext.Services;

/// <summary>Opt-in registration of this app's own native host. Never touches the installed old downloader's host.</summary>
public static class BrowserRegistration
{
    public const string HostName = "com.fufeng.next";
    public static string ManifestPath => Path.Combine(AppPaths.NativeHostsDirectory, HostName + ".json");
    static readonly string[] Browsers = { @"Software\Google\Chrome\NativeMessagingHosts", @"Software\Microsoft\Edge\NativeMessagingHosts" };

    public static void Apply(bool enabled)
    {
        string? manifest = null;
        if (enabled)
        {
            Directory.CreateDirectory(AppPaths.NativeHostsDirectory);
            manifest = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["name"] = HostName,
                ["description"] = "扶风下载器（新版）— 本机扩展唤起",
                ["path"] = AppPaths.ExePath,
                ["type"] = "stdio",
                ["allowed_origins"] = new[] { BrowserBridge.ExtensionOrigin + "/" }
            }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            var temp = ManifestPath + ".tmp"; File.WriteAllText(temp, manifest); File.Move(temp, ManifestPath, true);
        }
        foreach (var browser in Browsers)
        {
            if (enabled)
            {
                using var key = Registry.CurrentUser.CreateSubKey(browser + "\\" + HostName, true);
                key.SetValue("", ManifestPath, RegistryValueKind.String);
            }
            else Registry.CurrentUser.DeleteSubKeyTree(browser + "\\" + HostName, false);
        }
    }

    /// <summary>Copies the bundled unpacked extension to a stable per-user folder so it survives test-folder moves.</summary>
    public static bool IsExtensionCurrent()
    {
        try
        {
            string source = AppPaths.ExtensionDirectory;
            string destination = AppPaths.InstalledExtensionDirectory;
            if (!Directory.Exists(destination)) return false;
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(destination, Path.GetRelativePath(source, file));
                if (!File.Exists(target) || new FileInfo(target).Length != new FileInfo(file).Length) return false;
                if (!File.ReadAllBytes(target).AsSpan().SequenceEqual(File.ReadAllBytes(file))) return false;
            }
            return File.Exists(Path.Combine(source, "manifest.json"));
        }
        catch { return false; }
    }

    public static string StageExtension()
    {
        string source = Path.Combine(AppPaths.ExtensionDirectory, "manifest.json");
        if (!File.Exists(source)) throw new FileNotFoundException("随附的浏览器扩展文件不完整。", source);
        Directory.CreateDirectory(AppPaths.DataDirectory);
        string destination = AppPaths.InstalledExtensionDirectory;
        if (IsExtensionCurrent()) return destination;
        string staging = destination + ".staging-" + Guid.NewGuid().ToString("N");
        try
        {
            CopyDirectory(AppPaths.ExtensionDirectory, staging);
            if (Directory.Exists(destination))
            {
                string old = destination + ".old-" + Guid.NewGuid().ToString("N");
                try { Directory.Move(destination, old); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new IOException("浏览器正在使用旧版扩展文件。请关闭浏览器或先在扩展管理页移除旧扩展，再重新打开扶风下载器。"); }
                try { Directory.Move(staging, destination); }
                catch { try { Directory.Move(old, destination); } catch { } throw; }
                try { Directory.Delete(old, true); } catch { }
            }
            else Directory.Move(staging, destination);
            return destination;
        }
        finally { try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { } }
    }

    static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(source, file);
            string target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, true);
        }
    }

    public static void OpenExtensions(string browser)
    {
        string exe = browser == "msedge" ? FindBrowser("msedge.exe", @"Application\msedge.exe") : browser == "chrome" ? FindBrowser("chrome.exe", @"Application\chrome.exe") : throw new ArgumentOutOfRangeException(nameof(browser));
        // Edge 的内部页面协议是 edge://，不是 msedge://；传错只会开出一个普通新标签页。
        Process.Start(new ProcessStartInfo(exe, browser == "msedge" ? "edge://extensions/" : "chrome://extensions/") { UseShellExecute = true });
    }

    static string FindBrowser(string exeName, string relative)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                using var key = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + exeName);
                string? value = (key?.GetValue("") as string)?.Trim().Trim('"');
                if (!string.IsNullOrWhiteSpace(value) && File.Exists(value)) return value;
            }
            catch { }
        }
        string vendor = exeName.StartsWith("msedge", StringComparison.OrdinalIgnoreCase) ? @"Microsoft\Edge" : @"Google\Chrome";
        foreach (var root in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;
            string candidate = Path.Combine(root, vendor, relative);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException(exeName.StartsWith("msedge", StringComparison.OrdinalIgnoreCase) ? "这台电脑上没有找到 Microsoft Edge。" : "这台电脑上没有找到 Google Chrome。");
    }
}
