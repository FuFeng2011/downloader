using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FufengNext.Models;
using FufengNext.Services;
using Microsoft.Win32;

namespace FufengNext.Dialogs;

/// <summary>A compact, non-modal confirmation card anchored at the desktop work area's lower-right corner.</summary>
public sealed class BrowserConfirmWindow : Window
{
    readonly double _bottomOffset;
    readonly TextBox _url, _fileName, _directory;
    readonly TextBlock _error, _locationText;
    readonly StackPanel _details;
    readonly Button _toggle;
    bool _done;
    public DownloadRequest? Result { get; private set; }
    public bool IsExpanded => _details.Visibility == Visibility.Visible;

    public BrowserConfirmWindow(AppSettings settings, BrowserIncoming incoming, double bottomOffset = 0)
    {
        _bottomOffset = bottomOffset;
        Title = "浏览器下载"; Width = 436; SizeToContent = SizeToContent.Height; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.Manual; ShowInTaskbar = false; ShowActivated = false; Topmost = true;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");

        var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(18, 12, 12, 12), Margin = new Thickness(12), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "CardBrush"); card.SetResourceReference(Border.BorderBrushProperty, "StrokeStrongBrush"); card.SetResourceReference(Border.EffectProperty, "CardShadow");
        Content = card;
        var body = new StackPanel(); card.Child = body;

        var header = new Grid(); header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var caption = DialogKit.Text("浏览器下载", 13, "AccentForegroundBrush", false, FontWeights.SemiBold); caption.VerticalAlignment = VerticalAlignment.Center; header.Children.Add(caption);
        var close = new Button { Content = "×", FontSize = 18, Width = 40, Height = 40, Padding = new Thickness(0), ToolTip = "取消", IsTabStop = true };
        close.Style = (Style)Application.Current.FindResource("GhostIconButtonStyle"); close.Click += (_, _) => Reject(); Grid.SetColumn(close, 1); header.Children.Add(close);
        body.Children.Add(header);

        string suggested = SuggestedName(incoming);
        var nameText = new TextBlock { Text = suggested, FontSize = 15, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = suggested, Margin = new Thickness(1, -2, 10, 0) };
        nameText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush"); body.Children.Add(nameText);
        string host = ""; try { host = new Uri(incoming.Url).Host; } catch { }
        string detail = (incoming.Size > 0 ? ByteText.Format(incoming.Size) : "大小未知") + (host.Length > 0 ? " · " + host : "");
        var meta = DialogKit.Text(detail, 12.5, "TextSecondaryBrush", false); meta.Margin = new Thickness(1, 3, 10, 0); meta.TextTrimming = TextTrimming.CharacterEllipsis; meta.ToolTip = detail; body.Children.Add(meta);
        _locationText = DialogKit.Text("保存到  " + settings.DownloadDirectory, 12.5, "TextMutedBrush", false); _locationText.Margin = new Thickness(1, 8, 10, 0); _locationText.TextTrimming = TextTrimming.CharacterEllipsis; _locationText.ToolTip = settings.DownloadDirectory; body.Children.Add(_locationText);

        _details = new StackPanel { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 4, 0) };
        _details.Children.Add(SmallLabel("下载链接"));
        _url = Box(incoming.Url, 16000); _url.AcceptsReturn = true; _url.TextWrapping = TextWrapping.Wrap; _url.Height = 68; _url.VerticalContentAlignment = VerticalAlignment.Top; ScrollViewer.SetVerticalScrollBarVisibility(_url, ScrollBarVisibility.Auto); _details.Children.Add(_url);
        _details.Children.Add(SmallLabel("文件名"));
        _fileName = Box(suggested, 240); _details.Children.Add(_fileName);
        _details.Children.Add(SmallLabel("保存到"));
        var dirRow = new Grid(); dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _directory = Box(settings.DownloadDirectory, 1000); dirRow.Children.Add(_directory);
        var browse = DialogKit.Button("选择…"); browse.Margin = new Thickness(8, 0, 0, 0); browse.Padding = new Thickness(12, 0, 12, 0); Grid.SetColumn(browse, 1); browse.Click += (_, _) => Browse(); dirRow.Children.Add(browse); _details.Children.Add(dirRow);
        _error = DialogKit.Text("", 12.5, "DangerBrush"); _error.Margin = new Thickness(0, 7, 0, 0); _error.Visibility = Visibility.Collapsed; _details.Children.Add(_error);
        body.Children.Add(_details);

        var actions = new Grid { Margin = new Thickness(0, 10, 4, 0) }; actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _toggle = DialogKit.Button("更改"); _toggle.Padding = new Thickness(12, 0, 12, 0); _toggle.HorizontalAlignment = HorizontalAlignment.Left; _toggle.ToolTip = "检查或修改链接、文件名和保存位置"; _toggle.Click += (_, _) => SetExpanded(!IsExpanded); actions.Children.Add(_toggle);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var cancel = DialogKit.Button("取消"); cancel.Margin = new Thickness(0, 0, 8, 0); cancel.Click += (_, _) => Reject();
        var download = DialogKit.Button("下载", "PrimaryButtonStyle"); download.Click += (_, _) => Submit();
        buttons.Children.Add(cancel); buttons.Children.Add(download); Grid.SetColumn(buttons, 1); actions.Children.Add(buttons); body.Children.Add(actions);

        Loaded += (_, _) => PositionBottomRight();
        SizeChanged += (_, _) => { if (IsLoaded) PositionBottomRight(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Reject(); } };
        Closed += (_, _) => _done = true;
    }

    static string SuggestedName(BrowserIncoming incoming)
    {
        string suggested = incoming.FileName ?? "";
        if (suggested.Length > 0) return ByteText.FileSafe(suggested);
        try { if (Uri.TryCreate(incoming.Url, UriKind.Absolute, out var u)) suggested = Uri.UnescapeDataString(Path.GetFileName(u.AbsolutePath)); } catch { }
        return string.IsNullOrWhiteSpace(suggested) ? "下载文件" : ByteText.FileSafe(suggested);
    }
    static TextBox Box(string text, int max) { var b = new TextBox { Text = text, MaxLength = max }; b.Style = (Style)Application.Current.FindResource("FufengTextBoxStyle"); return b; }
    static TextBlock SmallLabel(string s) { var t = DialogKit.Text(s, 12.5, "TextSecondaryBrush"); t.Margin = new Thickness(0, 8, 0, 4); return t; }
    void PositionBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left + 6, area.Right - ActualWidth - 6);
        Top = Math.Max(area.Top + 6, area.Bottom - ActualHeight - 6 - _bottomOffset);
    }
    void SetExpanded(bool expanded)
    {
        _details.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed; _toggle.Content = expanded ? "收起" : "更改";
    }
    void ShowError(string message, Control? focus) { if (!IsExpanded) SetExpanded(true); _error.Text = message; _error.Visibility = Visibility.Visible; try { focus?.Focus(); } catch { } }
    void Browse()
    {
        try
        {
            var dlg = new OpenFolderDialog { Title = "选择保存位置", Multiselect = false };
            if (Directory.Exists(_directory.Text)) dlg.InitialDirectory = _directory.Text;
            if (dlg.ShowDialog(this) == true) _directory.Text = dlg.FolderName;
        }
        catch (Exception ex) { ShowError(DownloadErrors.Describe(ex), _directory); }
    }
    void Submit()
    {
        string url = _url.Text.Trim();
        if (url.Length > 16000 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.UserInfo.Length > 0) { ShowError("请填写以 http 或 https 开头的普通下载链接，不要包含账号或密码。", _url); return; }
        string name = _fileName.Text.Trim();
        if (!ByteText.IsValidFileName(name)) { ShowError("文件名里有不能使用的符号、是系统保留名称、太长，或只由空白和点组成。请修改文件名。", _fileName); return; }
        string dir = _directory.Text.Trim();
        if (dir.Length == 0) { ShowError("请填写保存位置。", _directory); return; }
        try { dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir)); Directory.CreateDirectory(dir); var probe = Path.Combine(dir, ".fufeng-write-" + Guid.NewGuid().ToString("N")); File.WriteAllText(probe, ""); File.Delete(probe); }
        catch (Exception ex) { ShowError("无法写入这个保存位置。请换一个有写入权限的文件夹。" + DownloadErrors.Describe(ex), _directory); return; }
        if (dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0) { ShowError("保存位置含有不能使用的字符，请重新选择。", _directory); return; }
        _locationText.Text = "保存到  " + dir; _locationText.ToolTip = dir; _error.Visibility = Visibility.Collapsed;
        Result = new DownloadRequest(url, name, dir); Finish();
    }
    void Reject() { Result = null; Finish(); }
    void Finish() { if (_done) return; _done = true; Close(); }
}
