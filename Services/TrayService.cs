using Drawing = System.Drawing;
using Forms = System.Windows.Forms;
namespace FufengNext.Services;

// The notification-area icon lives outside the visual tree, so it uses the built-in WinForms wrapper. It never creates a second message loop.
public sealed class TrayService : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    public event Action? ShowRequested;
    public event Action? ExitRequested;
    public TrayService()
    {
        Drawing.Icon? icon = null;
        try { icon = Drawing.Icon.ExtractAssociatedIcon(AppPaths.ExePath); } catch { }
        _icon = new Forms.NotifyIcon { Icon = icon ?? Drawing.SystemIcons.Application, Text = "扶风下载器", Visible = true };
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("打开扶风下载器", null, (_, _) => ShowRequested?.Invoke());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出", null, (_, _) => ExitRequested?.Invoke());
        _icon.ContextMenuStrip = menu;
        _icon.DoubleClick += (_, _) => ShowRequested?.Invoke();
        _icon.BalloonTipClicked += OnBalloonClick;
    }
    void OnBalloonClick(object? sender, EventArgs e) => ShowRequested?.Invoke();
    public void Notify(string title, string message)
    {
        try { _icon.ShowBalloonTip(5000, title, message, Forms.ToolTipIcon.Info); } catch { }
    }
    public void Dispose()
    {
        try { _icon.Visible = false; _icon.ContextMenuStrip?.Dispose(); _icon.Dispose(); } catch { }
    }
}
