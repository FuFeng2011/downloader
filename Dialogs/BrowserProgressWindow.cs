using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FufengNext.Models;
using FufengNext.Services;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using ProgressBar = System.Windows.Controls.ProgressBar;

namespace FufengNext.Dialogs;

/// <summary>Small always-on-top progress view for hand-offs from the browser. It owns no download work.</summary>
public sealed class BrowserProgressWindow : FluentWindow
{
    sealed class RowUi
    {
        public required Border Host { get; init; }
        public required TextBlock Name { get; init; }
        public required TextBlock Percent { get; init; }
        public required TextBlock Detail { get; init; }
        public required ProgressBar Bar { get; init; }
    }

    readonly DownloadCoordinator _coordinator;
    readonly HashSet<string> _ids = new();
    readonly Dictionary<string, RowUi> _rows = new();
    readonly StackPanel _stack = new();
    readonly TextBlock _summary;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    bool _allowClose, _closing;

    public BrowserProgressWindow(DownloadCoordinator coordinator)
    {
        _coordinator = coordinator;
        var host = DialogKit.MakeWindow("浏览器下载", 376);
        WindowStartupLocation = WindowStartupLocation.Manual; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false; Topmost = true; MinHeight = 0;
        WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType.Acrylic; ExtendsContentIntoTitleBar = true; WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference.Round;
        Background = Brushes.Transparent; Width = host.Width; SizeToContent = SizeToContent.Height; FontFamily = host.FontFamily; Title = host.Title;
        var c = host.Content; host.Content = null; Content = c;
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        var panel = (StackPanel)((Grid)Content).Children[1];
        panel.Margin = new Thickness(16, 0, 16, 14);
        _summary = DialogKit.Text("", 13, "TextSecondaryBrush"); _summary.Margin = new Thickness(2, 0, 0, 8); panel.Children.Add(_summary);
        panel.Children.Add(_stack);
        _timer.Tick += (_, _) => RefreshRows();
        Loaded += (_, _) =>
        {
            PositionBottomRight();
        };
        Closing += (_, e) =>
        {
            if (_allowClose) { _timer.Stop(); return; }
            e.Cancel = true; Hide();
        };
        SizeChanged += (_, _) => { if (IsVisible) PositionBottomRight(); };
        _timer.Start();
    }

    public void Track(DownloadTask task)
    {
        if (_allowClose) return;
        _closing = false;
        _ids.Add(task.Id);
        if (!IsVisible)
        {
            Show();
        }
        RefreshRows();
    }

    public void TaskEnded(DownloadTask task)
    {
        if (!_ids.Remove(task.Id)) return;
        if (_rows.Remove(task.Id, out var row)) _stack.Children.Remove(row.Host);
        UpdateSummary();
        if (_ids.Count == 0) FadeAndClose();
    }

    public bool IsTracking(string id) => _ids.Contains(id);
    public void ForceClose() { _allowClose = true; _timer.Stop(); Close(); }

    void RefreshRows()
    {
        if (!_ids.Any()) return;
        var all = _coordinator.Snapshot();
        foreach (var id in _ids.ToList())
        {
            var t = all.FirstOrDefault(x => x.Id == id);
            if (t == null) continue;
            if (t.DeletedAt != null || t.Status is DownloadStatus.Completed or DownloadStatus.Failed) { _ids.Remove(id); if (_rows.Remove(id, out var gone)) _stack.Children.Remove(gone.Host); continue; }
            if (!_rows.TryGetValue(id, out var row))
            {
                row = MakeRow(t); _rows[id] = row; _stack.Children.Add(row.Host);
            }
            if (row.Name.Text != t.FileName) row.Name.Text = t.FileName;
            if (row.Percent.Text != t.PercentDisplay) row.Percent.Text = t.PercentDisplay;
            if (row.Detail.Text != t.DetailLine) row.Detail.Text = t.DetailLine;
            var value = (double)t.ProgressPercent; if (Math.Abs(row.Bar.Value - value) > 0.01) row.Bar.Value = value;
        }
        UpdateSummary();
        if (_ids.Count == 0) FadeAndClose();
    }

    RowUi MakeRow(DownloadTask t)
    {
        var host = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 11), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1) };
        host.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); host.SetResourceReference(Border.BorderBrushProperty, "StrokeBrush");
        var body = new StackPanel(); host.Child = body;
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = new TextBlock { Text = t.FileName, FontSize = 13.5, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 10, 0) };
        name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var percent = new TextBlock { Text = t.PercentDisplay, FontSize = 13, FontWeight = FontWeights.SemiBold };
        percent.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        Grid.SetColumn(percent, 1); top.Children.Add(name); top.Children.Add(percent); body.Children.Add(top);
        var bar = new ProgressBar { Maximum = 100, Minimum = 0, Value = Math.Clamp(t.ProgressPercent, 0, 100), Margin = new Thickness(0, 9, 0, 0), IsHitTestVisible = false };
        bar.Style = (Style)Application.Current.FindResource("FufengProgressStyle"); body.Children.Add(bar);
        var detail = new TextBlock { Text = t.DetailLine, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 6, 0, 0) };
        detail.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush"); body.Children.Add(detail);
        return new RowUi { Host = host, Name = name, Percent = percent, Detail = detail, Bar = bar };
    }

    void UpdateSummary()
    {
        var live = _coordinator.Snapshot().Where(t => _ids.Contains(t.Id)).ToList();
        int paused = live.Count(t => t.Status == DownloadStatus.Paused);
        string s = live.Count == 0 ? "正在收起…" : live.All(t => t.Status == DownloadStatus.Paused) ? "已暂停，可以在主窗口继续" : paused > 0 ? "正在下载 · 部分任务已暂停" : "正在下载 · 可继续使用浏览器";
        if (_summary.Text != s) _summary.Text = s;
    }

    void PositionBottomRight()
    {
        var area = SystemParameters.WorkArea;
        Left = Math.Max(area.Left + 10, area.Right - ActualWidth - 18);
        Top = Math.Max(area.Top + 10, area.Bottom - ActualHeight - 18);
    }

    void FadeAndClose()
    {
        if (_closing || _allowClose) return;
        _closing = true;
        var linger = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(320) };
        linger.Tick += (_, _) => { linger.Stop(); if (_closing && _ids.Count == 0) { _allowClose = true; Close(); } };
        linger.Start();
    }
}
