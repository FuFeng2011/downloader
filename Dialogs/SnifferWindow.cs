using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FufengNext.Models;
using FufengNext.Services;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;

namespace FufengNext.Dialogs;

/// <summary>Desktop view of media found by the companion browser extension. Reports stay in memory only.</summary>
public sealed class SnifferWindow : FluentWindow
{
    readonly BrowserBridge _bridge;
    readonly DownloadCoordinator _coordinator;
    readonly AppSettings _settings;
    readonly StackPanel _list = new();
    readonly StackPanel _empty = new();
    readonly TextBlock _count, _notice;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    string _signature = "";

    public SnifferWindow(BrowserBridge bridge, DownloadCoordinator coordinator, AppSettings settings)
    {
        _bridge = bridge; _coordinator = coordinator; _settings = settings.Clone();
        var host = DialogKit.MakeWindow("资源嗅探", 780, 640);
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Acrylic; ExtendsContentIntoTitleBar = true; WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;
        Background = Brushes.Transparent; Width = host.Width; Height = host.Height; FontFamily = host.FontFamily; Title = host.Title;
        var content = host.Content; host.Content = null; Content = content;
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        var panel = (StackPanel)((Grid)Content).Children[1]; panel.Margin = new Thickness(24, 10, 24, 18);

        var header = new Grid(); header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = DialogKit.Text("浏览器发现的媒体", 19, "TextPrimaryBrush", false, FontWeights.SemiBold); header.Children.Add(title);
        _count = DialogKit.Text("", 12.5, "TextSecondaryBrush"); _count.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(_count, 1); header.Children.Add(_count);
        panel.Children.Add(header);
        var intro = DialogKit.Text("在浏览器中播放视频或加载音频后，发现的资源会出现在这里。", 13, "TextSecondaryBrush"); intro.Margin = new Thickness(0, 4, 0, 10); panel.Children.Add(intro);

        var listHost = new Grid { Height = 410 };
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 8, 0) };
        scroll.Content = _list; listHost.Children.Add(scroll);
        _empty.VerticalAlignment = VerticalAlignment.Center; _empty.HorizontalAlignment = HorizontalAlignment.Center; _empty.Width = 470;
        listHost.Children.Add(_empty); panel.Children.Add(listHost);

        var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _notice = DialogKit.Text("", 12.5, "TextSecondaryBrush"); _notice.VerticalAlignment = VerticalAlignment.Center; _notice.TextTrimming = TextTrimming.CharacterEllipsis; footer.Children.Add(_notice);
        var close = DialogKit.Button("关闭"); close.IsCancel = true; Grid.SetColumn(close, 1); close.Click += (_, _) => Close(); footer.Children.Add(close);
        panel.Children.Add(footer);

        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) => Refresh();
    }

    void Refresh()
    {
        var reports = _bridge.SniffSnapshot();
        string signature = _settings.BrowserTakeoverEnabled + "|" + string.Join("|", reports.Select(r => r.TabId + ":" + r.SeenAt.Ticks + ":" + string.Join(",", r.Items.Select(i => i.Url))));
        if (signature == _signature) return;
        _signature = signature; _list.Children.Clear();
        if (!_settings.BrowserTakeoverEnabled)
        {
            _count.Text = ""; ShowEmpty("资源嗅探没有开启", "请到 设置 → 浏览器接管，勾选「允许浏览器把下载交给扶风下载器」并保存。"); return;
        }
        var rows = reports.SelectMany(r => r.Items.Select(i => (Report: r, Item: i))).GroupBy(x => x.Item.Url).Select(g => g.First()).ToList();
        _count.Text = rows.Count > 0 ? $"{rows.Count} 个资源" : "";
        _empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (rows.Count == 0) { ShowEmpty("还没有发现媒体资源", "请确认浏览器里已加载新版扩展并开启接管，然后打开网页播放视频。发现的视频、音频和 HLS 地址会实时列在这里。"); return; }
        foreach (var row in rows) _list.Children.Add(MakeRow(row.Report, row.Item));
    }

    void ShowEmpty(string heading, string detail)
    {
        _empty.Children.Clear();
        var h = DialogKit.Text(heading, 17, "TextPrimaryBrush", true, FontWeights.SemiBold); h.HorizontalAlignment = HorizontalAlignment.Center; h.TextAlignment = TextAlignment.Center; _empty.Children.Add(h);
        var d = DialogKit.Text(detail, 13, "TextSecondaryBrush"); d.HorizontalAlignment = HorizontalAlignment.Center; d.TextAlignment = TextAlignment.Center; d.LineHeight = 22; d.Margin = new Thickness(0, 8, 0, 0); _empty.Children.Add(d);
    }

    Border MakeRow(BrowserSniffReport report, BrowserSniffItem item)
    {
        var row = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1) };
        row.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); row.SetResourceReference(Border.BorderBrushProperty, "StrokeBrush");
        var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        string label = MediaLabel(item.Url);
        var name = new TextBlock { Text = label, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = item.Url }; name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush"); info.Children.Add(name);
        string kindLabel = item.Kind == "audio" && KindLabel(item.Url) == "媒体资源" ? "AAC 音频" : KindLabel(item.Url);
        var meta = new TextBlock { Text = kindLabel + " · " + HostLabel(item.Url), FontSize = 12.5, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis }; meta.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush"); info.Children.Add(meta);
        grid.Children.Add(info);
        var download = DialogKit.Button("下载", "PrimaryButtonStyle"); download.Padding = new Thickness(18, 0, 18, 0); download.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(download, 1); grid.Children.Add(download);
        download.Click += (_, _) => StartDownload(report, item);
        row.Child = grid; return row;
    }

    void StartDownload(BrowserSniffReport report, BrowserSniffItem item)
    {
        try
        {
            var audio = item.Kind == "audio" ? null : report.Items.FirstOrDefault(x => x.Kind == "audio" && !x.Url.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase));
            var task = _coordinator.AddUrl(item.Url, null, _settings.DownloadDirectory, report.PageUrl, item.Cookie, true, report.UserAgent, true, audio?.Url, audio?.Cookie);
            _notice.SetResourceReference(TextBlock.ForegroundProperty, "AccentForegroundBrush");
            _notice.Text = "已加入下载：" + task.FileName;
        }
        catch (Exception ex)
        {
            _notice.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            _notice.Text = DownloadErrors.Describe(ex);
        }
    }

    static string MediaLabel(string raw)
    {
        try { var name = Uri.UnescapeDataString(new Uri(raw).AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? ""); if (name.Length > 0) return name.Length > 90 ? name[..89] + "…" : name; } catch { }
        return raw.Length > 90 ? raw[..89] + "…" : raw;
    }
    static string KindLabel(string raw)
    {
        try
        {
            string ext = Path.GetExtension(new Uri(raw).AbsolutePath).ToLowerInvariant();
            return ext switch { ".m3u8" => "HLS 视频", ".mp4" or ".m4v" or ".webm" or ".mkv" or ".mov" or ".flv" => ext[1..].ToUpperInvariant() + " 视频", ".mp3" or ".m4a" or ".flac" or ".wav" or ".aac" or ".ogg" => ext[1..].ToUpperInvariant() + " 音频", ".m4s" => "M4S 媒体分段", _ => "媒体资源" };
        }
        catch { return "媒体资源"; }
    }
    static string HostLabel(string raw) { try { return new Uri(raw).Host; } catch { return ""; } }
}