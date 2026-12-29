using Microsoft.Win32;
namespace FufengNext.Services;

public static class StartupManager
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string LegacyRunKey = @"SoftwareMicrosoftWindowsCurrentVersionRun";
    const string ValueName = "FufengNext";
    public static void Apply(bool enabled)
    {
        try { Registry.CurrentUser.DeleteSubKeyTree(LegacyRunKey, false); } catch { }
        using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
        if (enabled) key.SetValue(ValueName, "\"" + AppPaths.ExePath + "\" --autostart", RegistryValueKind.String);
        else key.DeleteValue(ValueName, false);
    }
}
