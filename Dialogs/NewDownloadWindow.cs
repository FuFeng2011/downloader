using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FufengNext.Models;
using FufengNext.Services;
using Microsoft.Win32;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using TitleBar = Wpf.Ui.Controls.TitleBar;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;
using WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference;

namespace FufengNext.Dialogs;

public sealed record DownloadRequest(string Url, string? FileName, string? SaveDirectory);

public sealed class NewDownloadWindow : FluentWindow
{
    readonly AppSettings _settings;
    readonly TextBox _links;
    readonly TextBox _fileName;
    readonly TextBox _directory;
    readonly TextBlock _error;
    public List<DownloadRequest> Requests { get; private set; } = new();

    public NewDownloadWindow(AppSettings settings, string? clip)
    {
        _settings = settings;
        var host = DialogKit.MakeWindow("新建下载", 660);
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowBackdropType = WindowBackdropType.Acrylic; ExtendsContentIntoTitleBar = true; WindowCornerPreference = WindowCornerPreference.Round;
        Background = Brushes.Transparent; Width = host.Width; SizeToContent = SizeToContent.Height; FontFamily = host.FontFamily; Title = host.Title;
        var c = host.Content; host.Content = null; Content = c;
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        var panel = (StackPanel)((Grid)Content).Children[1];

        panel.Children.Add(DialogKit.Text("下载链接", 13, "TextSecondaryBrush"));
        _links = new TextBox { Text = clip ?? "", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 112, VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 0, 0), MaxLength = 100000 };
        _links.Style = (Style)Application.Current.FindResource("FufengTextBoxStyle");
        ScrollViewer.SetVerticalScrollBarVisibility(_links, ScrollBarVisibility.Auto);
        panel.Children.Add(_links);
        var hint = DialogKit.Text("支持 http、https 链接，以及磁力链接。每行粘贴一个，可一次添加多个。", 12.5, "TextSecondaryBrush");
        hint.Margin = new Thickness(0, 6, 0, 0); panel.Children.Add(hint);

        panel.Children.Add(Label("文件名（可选）"));
        _fileName = new TextBox { Margin = new Thickness(0, 6, 0, 0), MaxLength = 240 };
        _fileName.Style = (Style)Application.Current.FindResource("FufengTextBoxStyle");
        panel.Children.Add(_fileName);
        panel.Children.Add(DialogKit.Text("留空会按服务器提供的名称或链接自动命名。一次添加多个链接时，此项不生效。", 12.5, "TextSecondaryBrush"));

        panel.Children.Add(Label("保存到"));
        var dirRow = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _directory = new TextBox { Text = settings.DownloadDirectory, MaxLength = 1000 };
        _directory.Style = (Style)Application.Current.FindResource("FufengTextBoxStyle");
        dirRow.Children.Add(_directory);
        var browse = DialogKit.Button("选择…"); browse.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(browse, 1); browse.Click += (_, _) => Browse();
        dirRow.Children.Add(browse); panel.Children.Add(dirRow);

        _error = DialogKit.Text("", 13, "DangerBrush"); _error.Margin = new Thickness(0, 10, 0, 0); _error.Visibility = Visibility.Collapsed; panel.Children.Add(_error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var cancel = DialogKit.Button("取消"); cancel.Margin = new Thickness(0, 0, 8, 0); cancel.IsCancel = true; cancel.Click += (_, _) => Close();
        var start = DialogKit.Button("开始下载", "PrimaryButtonStyle"); start.Click += (_, _) => Submit();
        buttons.Children.Add(cancel); buttons.Children.Add(start); panel.Children.Add(buttons);
        Loaded += (_, _) => { _links.Focus(); _links.CaretIndex = _links.Text.Length; };
    }

    static TextBlock Label(string s) { var t = DialogKit.Text(s, 13, "TextSecondaryBrush"); t.Margin = new Thickness(0, 16, 0, 0); return t; }
    void ShowError(string message) { _error.Text = message; _error.Visibility = Visibility.Visible; }
    void Browse()
    {
        try
        {
            var dlg = new OpenFolderDialog { Title = "选择保存位置", Multiselect = false };
            if (Directory.Exists(_directory.Text)) dlg.InitialDirectory = _directory.Text;
            if (dlg.ShowDialog(this) == true) _directory.Text = dlg.FolderName;
        }
        catch (Exception ex) { ShowError(DownloadErrors.Describe(ex)); }
    }
    void Submit()
    {
        var lines = _links.Text.Replace("\r", "\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (lines.Count == 0) { ShowError("请先粘贴下载链接。"); _links.Focus(); return; }
        foreach (var line in lines)
        {
            if (line.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)) continue;
            if (Uri.TryCreate(line, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)) continue;
            ShowError("有无法识别的链接。请确认每一项都以 http、https 或 magnet 开头，并且每行只有一个。"); _links.Focus(); return;
        }
        string dir = _directory.Text.Trim();
        if (dir.Length == 0) { ShowError("请填写保存位置。"); _directory.Focus(); return; }
        try { dir = Path.GetFullPath(dir); Directory.CreateDirectory(dir); var probe = Path.Combine(dir, ".fufeng-write-" + Guid.NewGuid().ToString("N")); File.WriteAllText(probe, ""); File.Delete(probe); }
        catch (Exception ex) { ShowError("无法写入这个保存位置。请换一个有写入权限的文件夹。" + DownloadErrors.Describe(ex)); return; }
        string? name = lines.Count == 1 ? _fileName.Text.Trim() : null;
        if (!string.IsNullOrEmpty(name) && (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")) { ShowError("文件名里含有不能使用的符号，请修改，或留空自动命名。"); _fileName.Focus(); return; }
        Requests = lines.Select(l => new DownloadRequest(l, string.IsNullOrEmpty(name) ? null : name, dir)).ToList();
        DialogResult = true;
    }
}
