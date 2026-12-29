using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FufengNext.Dialogs;
using FufengNext.Models;
using FufengNext.Services;
using Microsoft.Win32;
using Wpf.Ui.Controls;

namespace FufengNext;

public partial class MainWindow : FluentWindow
{
    enum ViewMode { Active, Done, Trash }
    readonly DownloadCoordinator _coordinator;
    AppSettings _settings;
    readonly ObservableCollection<DownloadTask> _visibleTasks = new();
    readonly DispatcherTimer _uiTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    ViewMode _view = ViewMode.Active;
    string _filter = "All";
    bool _loading = true;
    bool _allowClose;
    DateTime _lastThemeCheck = DateTime.MinValue;
    string? _transientStatus;
    DateTime _transientUntil;
    readonly TrayService _tray;
    DateTime _lastClipboardCheck = DateTime.MinValue;
    string? _lastClipboardText;
    ShutdownCountdownWindow? _shutdownCountdown;
    BrowserProgressWindow? _browserProgress;
    readonly Queue<BrowserIncoming> _browserConfirmQueue = new();
    BrowserConfirmWindow? _browserConfirm;
    public BrowserBridge? SniffBridge { get; set; }

    public MainWindow(DownloadCoordinator coordinator, AppSettings settings)
    {
        _coordinator = coordinator;
        _settings = settings;
        InitializeComponent();
        TaskList.ItemsSource = _visibleTasks;
        VersionText.Text = "版本 " + AppPaths.VersionDisplay;
        var dash = AppPaths.VersionDisplay.IndexOf('-');
        BetaBadge.Text = dash >= 0 ? AppPaths.VersionDisplay[(dash + 1)..] : ""; BetaBadge.Visibility = dash >= 0 ? Visibility.Visible : Visibility.Collapsed;
        ApplyTouchMetrics();
        _tray = new TrayService();
        _tray.ShowRequested += () => { try { Dispatcher.BeginInvoke(ShowFromBackground); } catch { } };
        _tray.ExitRequested += () => { try { Dispatcher.BeginInvoke(ExitFromTray); } catch { } };
        _lastClipboardText = ReadClipboardText();
        _coordinator.Finished += OnWorkerFinished;
        _coordinator.Notice += OnWorkerNotice;
        _uiTimer.Tick += (_, _) => RefreshAll();
        Loaded += (_, _) => { _loading = false; RefreshAll(); _uiTimer.Start(); };
        Closing += Window_Closing;
        Closed += (_, _) => { _uiTimer.Stop(); _browserConfirmQueue.Clear(); _browserConfirm?.Close(); _tray.Dispose(); _coordinator.Finished -= OnWorkerFinished; _coordinator.Notice -= OnWorkerNotice; _shutdownCountdown?.Close(); _browserProgress?.ForceClose(); };
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) { /* animations remain cheap while hidden */ } };
    }

    public void AllowRealClose() { _allowClose = true; }

    public void ShowFromBackground()
    {
        if (_allowClose) return;
        try
        {
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Topmost = true; Activate(); Topmost = false;
        }
        catch { }
    }

    static string? ReadClipboardText()
    {
        try { return Clipboard.ContainsText() ? Clipboard.GetText() : null; } catch { return null; }
    }

    static bool LooksLikeDownloadLink(string text) => text.Length is > 0 and < 8192 && !text.Any(c => c is '\r' or '\n' or '\t') && (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase));

    void ApplyTouchMetrics()
    {
        double hit = _settings.TouchMode ? 48 : 40;
        Application.Current.Resources["HitSize"] = hit;
        Application.Current.Resources["TaskSpacing"] = _settings.TouchMode ? 16d : 10d;
    }

    void SaveSettings()
    {
        try { JsonFiles.Save(AppPaths.SettingsFile, _settings); }
        catch { ShowTransient("暂时无法保存设置，请检查本地数据目录的写入权限。", true); }
    }

    void OnWorkerFinished(DownloadTask task, bool ok)
    {
        try { Dispatcher.BeginInvoke(() => HandleFinished(task, ok)); } catch { }
    }
    void OnWorkerNotice(string message)
    {
        try { Dispatcher.BeginInvoke(() => ShowTransient(message, true)); } catch { }
    }
    void HandleFinished(DownloadTask task, bool ok)
    {
        RefreshAll();
        if (task.DeletedAt != null) return;
        if (task.FromBrowser)
        {
            _browserProgress?.TaskEnded(task);
            if (ok)
            {
                if (_settings.CompletionAction == CompletionAction.OpenFile) TryOpenPath(Path.Combine(task.SaveDirectory, task.FileName));
                else if (_settings.CompletionAction == CompletionAction.OpenFolder) TryOpenFolder(task.SaveDirectory);
            }
            if (_settings.BrowserNotifications)
            {
                try { new ResultWindow(task, ok, _coordinator, true, t => EnsureBrowserProgress(t)).Show(); } catch { }
            }
        }
        else
        {
        if (ok)
        {
            if (_settings.TrayNotificationEnabled) _tray.Notify("下载完成", task.FileName);
            if (_settings.CompletionAction == CompletionAction.OpenFile) TryOpenPath(Path.Combine(task.SaveDirectory, task.FileName));
            else if (_settings.CompletionAction == CompletionAction.OpenFolder) TryOpenFolder(task.SaveDirectory);
            try { new ResultWindow(task, true, _coordinator) { Owner = this }.Show(); } catch { }
        }
        else
        {
            if (_settings.TrayNotificationEnabled) _tray.Notify("下载没有完成", task.FileName + "：" + (string.IsNullOrWhiteSpace(task.Error) ? "可以重试或更换链接。" : task.Error));
            try { new ResultWindow(task, false, _coordinator) { Owner = this }.Show(); } catch { }
        }
        }
        if (ok && _settings.CompletionAction == CompletionAction.Shutdown)
        {
            var all = _coordinator.Snapshot();
            bool allDone = all.Any(t => t.DeletedAt == null) && all.Where(t => t.DeletedAt == null).All(t => t.Status == DownloadStatus.Completed);
            if (allDone && (_shutdownCountdown == null || !_shutdownCountdown.IsVisible))
            {
                _shutdownCountdown = new ShutdownCountdownWindow();
                _shutdownCountdown.Closed += (_, _) => _shutdownCountdown = null;
                _shutdownCountdown.Show();
            }
        }
    }

    void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (!_allowClose && _settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        _uiTimer.Stop();
        _coordinator.ShutdownAndSave();
    }

    public void ExitFromTray()
    {
        _allowClose = true;
        Close();
        Application.Current.Shutdown();
    }

    void RefreshAll()
    {
        if (_loading) return;
        try
        {
            foreach (var browserTask in _coordinator.Snapshot().Where(t => t.FromBrowser && t.Status is DownloadStatus.Queued or DownloadStatus.Downloading)) EnsureBrowserProgress(browserTask);
            var now = DateTime.Now;
            if ((now - _lastThemeCheck).TotalMilliseconds > 900)
            {
                _lastThemeCheck = now;
                ThemeManager.Apply(false);
            }
            PollClipboard(now);
            var all = _coordinator.Snapshot();
            int activeCount = all.Count(t => t.DeletedAt == null && t.Status != DownloadStatus.Completed);
            int doneCount = all.Count(t => t.DeletedAt == null && t.Status == DownloadStatus.Completed);
            int trashCount = all.Count(t => t.DeletedAt != null);
            if (CountActive.Text != activeCount.ToString()) CountActive.Text = activeCount.ToString();
            if (CountDone.Text != doneCount.ToString()) CountDone.Text = doneCount.ToString();
            if (CountTrash.Text != trashCount.ToString()) CountTrash.Text = trashCount.ToString();

            IEnumerable<DownloadTask> query = _view switch
            {
                ViewMode.Done => all.Where(t => t.DeletedAt == null && t.Status == DownloadStatus.Completed).OrderByDescending(t => t.CompletedAt),
                ViewMode.Trash => all.Where(t => t.DeletedAt != null).OrderByDescending(t => t.DeletedAt),
                _ => all.Where(t => t.DeletedAt == null && t.Status != DownloadStatus.Completed).OrderBy(t => t.CreatedAt)
            };
            if (_view == ViewMode.Active)
            {
                query = _filter switch
                {
                    "Downloading" => query.Where(t => t.Status == DownloadStatus.Downloading),
                    "Queued" => query.Where(t => t.Status == DownloadStatus.Queued),
                    "Paused" => query.Where(t => t.Status == DownloadStatus.Paused),
                    "Failed" => query.Where(t => t.Status == DownloadStatus.Failed),
                    _ => query
                };
            }
            string keyword = SearchBox?.Text?.Trim() ?? "";
            if (keyword.Length > 0) query = query.Where(t => t.FileName.Contains(keyword, StringComparison.OrdinalIgnoreCase) || t.Url.Contains(keyword, StringComparison.OrdinalIgnoreCase));
            Reconcile(query.ToList());
            UpdateEmptyState();
            UpdateChrome();
            UpdateStatus(all, now);
        }
        catch { /* transient UI races must never close the window */ }
    }

    void Reconcile(List<DownloadTask> desired)
    {
        var wanted = new HashSet<DownloadTask>(desired);
        for (int i = _visibleTasks.Count - 1; i >= 0; i--)
        {
            var item = _visibleTasks[i];
            if (!wanted.Contains(item)) { item.IsSelected = false; _visibleTasks.RemoveAt(i); }
        }
        for (int i = 0; i < desired.Count; i++)
        {
            var t = desired[i];
            if (i < _visibleTasks.Count && ReferenceEquals(_visibleTasks[i], t)) continue;
            int old = -1;
            for (int j = i + 1; j < _visibleTasks.Count; j++) if (ReferenceEquals(_visibleTasks[j], t)) { old = j; break; }
            if (old >= 0) _visibleTasks.Move(old, i); else _visibleTasks.Insert(i, t);
        }
    }

    void PollClipboard(DateTime now)
    {
        if (!_settings.ClipboardWatch || (now - _lastClipboardCheck).TotalMilliseconds < 900) return;
        _lastClipboardCheck = now;
        string? text = ReadClipboardText();
        if (text == null) return;
        text = text.Trim();
        if (text == _lastClipboardText) return;
        _lastClipboardText = text;
        if (!LooksLikeDownloadLink(text) || _view == ViewMode.Trash) return;
        try
        {
            _coordinator.AddUrl(text, saveDirectory: _settings.DownloadDirectory);
            GoActiveView();
            ShowTransient("从剪贴板发现一条下载链接，已开始下载。");
        }
        catch { /* Invalid or unsupported clipboard text is simply ignored. */ }
    }

    void UpdateEmptyState()
    {
        bool empty = _visibleTasks.Count == 0;
        EmptyState.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        TaskList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (!empty) return;
        bool searching = !string.IsNullOrWhiteSpace(SearchBox.Text);
        if (searching)
        {
            EmptyIcon.Symbol = SymbolRegular.Search24; EmptyTitle.Text = "没有找到匹配的任务";
            EmptyText.Text = "换一个关键词试试。搜索会同时查看文件名和下载链接。";
            EmptyActionButton.Visibility = Visibility.Collapsed;
        }
        else if (_view == ViewMode.Trash)
        {
            EmptyIcon.Symbol = SymbolRegular.Delete24; EmptyTitle.Text = "回收站是空的";
            EmptyText.Text = "移入回收站的任务会留在这里。保留期满后只清理记录，已经下载的文件仍留在原处。";
            EmptyActionButton.Visibility = Visibility.Collapsed;
        }
        else if (_view == ViewMode.Done)
        {
            EmptyIcon.Symbol = SymbolRegular.Checkmark24; EmptyTitle.Text = "还没有完成的任务";
            EmptyText.Text = "下载完成的文件会出现在这里。可以打开文件，也可以打开它所在的文件夹。";
            EmptyActionButton.Visibility = Visibility.Collapsed;
        }
        else if (_filter != "All")
        {
            EmptyIcon.Symbol = SymbolRegular.Filter24; EmptyTitle.Text = "这里暂时没有任务";
            EmptyText.Text = _filter switch
            {
                "Downloading" => "当前没有正在传输的任务。可以先查看等待或已暂停的任务。",
                "Queued" => "没有正在排队等待的任务。",
                "Paused" => "没有已暂停的任务。",
                "Failed" => "没有失败的任务。",
                _ => "换一个筛选条件试试。"
            };
            EmptyActionButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            EmptyIcon.Symbol = SymbolRegular.ArrowDownload24; EmptyTitle.Text = "还没有下载任务";
            EmptyText.Text = "粘贴下载链接，或把链接、种子文件拖到这里。";
            EmptyActionButton.Visibility = Visibility.Visible;
        }
    }

    void UpdateChrome()
    {
        var selected = _visibleTasks.Where(t => t.IsSelected).ToList();
        bool trash = _view == ViewMode.Trash;
        TorrentButton.Visibility = trash ? Visibility.Collapsed : Visibility.Visible;
        ResumeButton.Visibility = PauseButton.Visibility = _view == ViewMode.Active ? Visibility.Visible : Visibility.Collapsed;
        RestartButton.Visibility = DeleteButton.Visibility = trash ? Visibility.Collapsed : Visibility.Visible;
        TrashRestoreButton.Visibility = TrashDeleteButton.Visibility = trash ? Visibility.Visible : Visibility.Collapsed;
        if (_view == ViewMode.Active)
        {
            ResumeButton.IsEnabled = _visibleTasks.Any(t => t.CanResumeVisible);
            PauseButton.IsEnabled = _visibleTasks.Any(t => t.CanPauseVisible);
        }
        RestartButton.IsEnabled = selected.Count > 0;
        DeleteButton.IsEnabled = selected.Count > 0;
        TrashRestoreButton.IsEnabled = selected.Count > 0;
        TrashDeleteButton.IsEnabled = selected.Count > 0;
        NewButton.Visibility = trash ? Visibility.Collapsed : Visibility.Visible;
        FilterAll.Content = "全部";
    }

    void UpdateStatus(List<DownloadTask> all, DateTime now)
    {
        if (_transientUntil > now && _transientStatus != null)
        {
            StatusLeft.Text = _transientStatus;
            StatusDot.Fill = (Brush)Application.Current.FindResource("WarningBrush");
            return;
        }
        _transientStatus = null;
        if (_coordinator.StorageWarning != null)
        {
            StatusLeft.Text = "任务记录暂时无法保存";
            StatusDot.Fill = (Brush)Application.Current.FindResource("DangerBrush");
            return;
        }
        int running = all.Count(t => t.DeletedAt == null && t.Status == DownloadStatus.Downloading);
        int waiting = all.Count(t => t.DeletedAt == null && t.Status == DownloadStatus.Queued);
        long speed = all.Where(t => t.DeletedAt == null && t.Status == DownloadStatus.Downloading).Sum(t => Math.Max(0, t.SpeedBps));
        StatusLeft.Text = running > 0 ? $"正在下载 {running} 个任务" + (waiting > 0 ? $"，另有 {waiting} 个在等待" : "") : (waiting > 0 ? $"{waiting} 个任务等待开始" : "就绪");
        StatusRight.Text = running > 0 ? $"总速度 {ByteText.Format(speed)}/秒 · {running}/{Math.Max(1, _settings.MaxConcurrentTasks)} 个并发任务" : "";
        StatusDot.Fill = (Brush)Application.Current.FindResource(running > 0 ? "AccentBrush" : "TextMutedBrush");
    }

    void ShowTransient(string message, bool warning = false)
    {
        _transientStatus = message;
        _transientUntil = DateTime.Now.AddSeconds(4.5);
        if (_loading) return;
        StatusLeft.Text = message;
        StatusDot.Fill = (Brush)Application.Current.FindResource(warning ? "WarningBrush" : "AccentBrush");
    }


    // ---------- Navigation and filters ----------
    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsChecked(sender)) return;
        _view = ReferenceEquals(sender, NavDone) ? ViewMode.Done : ReferenceEquals(sender, NavTrash) ? ViewMode.Trash : ViewMode.Active;
        foreach (var t in _coordinator.Snapshot()) t.IsSelected = false;
        FiltersHost.Visibility = _view == ViewMode.Active ? Visibility.Visible : Visibility.Collapsed;
        PageTitle.Text = _view == ViewMode.Done ? "已完成" : _view == ViewMode.Trash ? "回收站" : "正在下载";
        RefreshAll();
    }
    static bool IsChecked(object sender) => sender is System.Windows.Controls.Primitives.ToggleButton tb && tb.IsChecked == true;
    void Filter_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading || !IsChecked(sender)) return;
        _filter = ReferenceEquals(sender, FilterDownloading) ? "Downloading" : ReferenceEquals(sender, FilterQueued) ? "Queued" : ReferenceEquals(sender, FilterPaused) ? "Paused" : ReferenceEquals(sender, FilterFailed) ? "Failed" : "All";
        RefreshAll();
    }
    void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchHint == null || SearchClearButton == null) return;
        bool empty = string.IsNullOrEmpty(SearchBox.Text);
        SearchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        SearchClearButton.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        if (!_loading) RefreshAll();
    }
    void SearchClear_Click(object sender, RoutedEventArgs e) { SearchBox.Text = ""; SearchBox.Focus(); }

    // ---------- Commands ----------
    void New_Click(object sender, RoutedEventArgs e)
    {
        string? clip = null;
        try
        {
            if (Clipboard.ContainsText())
            {
                var text = Clipboard.GetText().Trim();
                if (text.Length is > 0 and < 8192 && (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))) clip = text;
            }
        }
        catch { }
        var dlg = new NewDownloadWindow(_settings, clip) { Owner = this };
        if (dlg.ShowDialog() != true) return;
        int added = 0;
        foreach (var item in dlg.Requests)
        {
            try { _coordinator.AddUrl(item.Url, item.FileName, _settings.DownloadDirectory); added++; }
            catch (Exception ex) { ShowTransient(DownloadErrors.Describe(ex), true); }
        }
        if (added > 0) { GoActiveView(); ShowTransient($"已添加 {added} 个下载任务"); }
        RefreshAll();
    }

    void EnsureBrowserProgress(DownloadTask task)
    {
        if (!task.FromBrowser || task.DeletedAt != null) return;
        if (_browserProgress == null || !_browserProgress.IsTracking(task.Id))
        {
            var view = new BrowserProgressWindow(_coordinator);
            view.Closed += (_, _) => { if (ReferenceEquals(_browserProgress, view)) _browserProgress = null; };
            _browserProgress = view;
        }
        _browserProgress.Track(task);
    }

    /// <summary>Entry point for hand-offs received by the loopback bridge. Must run on the UI thread.</summary>
    public void AcceptBrowserRequest(BrowserIncoming incoming)
    {
        try
        {
            if (!_settings.BrowserTakeoverEnabled) return;
            if (_settings.BrowserConfirmBeforeDownload)
            {
                _browserConfirmQueue.Enqueue(incoming);
                ShowNextBrowserConfirm();
            }
            else
            {
                string fileName = incoming.FileName != null ? ByteText.FileSafe(incoming.FileName) : "";
                StartBrowserDownload(incoming.Url, fileName, _settings.DownloadDirectory, incoming);
            }
        }
        catch (Exception ex)
        {
            NotifyBrowserHandoffFailure(ex);
        }
    }

    void ShowNextBrowserConfirm()
    {
        if (_allowClose || _browserConfirm != null) return;
        while (_browserConfirmQueue.Count > 0)
        {
            var incoming = _browserConfirmQueue.Dequeue();
            double offset = 0;
            if (_browserProgress is { IsVisible: true } progress) { progress.UpdateLayout(); if (progress.ActualHeight > 0) offset = progress.ActualHeight + 14; }
            var card = new BrowserConfirmWindow(_settings, incoming, offset);
            _browserConfirm = card;
            card.Closed += (_, _) =>
            {
                if (!ReferenceEquals(_browserConfirm, card)) return;
                _browserConfirm = null;
                if (!_allowClose)
                {
                    if (card.Result is { } request)
                    {
                        try { StartBrowserDownload(request.Url, request.FileName ?? "", request.SaveDirectory ?? _settings.DownloadDirectory, incoming); }
                        catch (Exception ex) { NotifyBrowserHandoffFailure(ex); }
                    }
                    ShowNextBrowserConfirm();
                }
            };
            card.Show();
            return;
        }
    }

    void StartBrowserDownload(string url, string fileName, string directory, BrowserIncoming incoming)
    {
        var task = _coordinator.AddUrl(url, fileName.Length > 0 ? fileName : null, directory, incoming.Referer, incoming.Cookie, true, incoming.UserAgent, true, incoming.AudioUrl, incoming.AudioCookie);
        EnsureBrowserProgress(task);
        RefreshAll();
    }

    void NotifyBrowserHandoffFailure(Exception ex)
    {
        string message = DownloadErrors.Describe(ex);
        try { if (_settings.TrayNotificationEnabled) _tray.Notify("浏览器下载没有加入", message); } catch { }
        ShowTransient(message, true);
    }

    void GoActiveView()
    {
        if (_view != ViewMode.Active) NavActive.IsChecked = true;
        else if (_filter != "All") FilterAll.IsChecked = true;
    }

    void Torrent_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Clipboard.ContainsText() && Clipboard.GetText().Trim().StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))
            {
                _coordinator.AddUrl(Clipboard.GetText().Trim());
                GoActiveView(); ShowTransient("已添加磁力任务"); RefreshAll(); return;
            }
        }
        catch { }
        var dlg = new OpenFileDialog { Title = "选择种子文件", Filter = "种子文件 (*.torrent)|*.torrent", Multiselect = true, CheckFileExists = true };
        if (dlg.ShowDialog(this) != true) return;
        int added = 0;
        foreach (var file in dlg.FileNames)
        {
            try { _coordinator.AddTorrentFile(file); added++; }
            catch (Exception ex) { ShowTransient(DescribeOpen(ex), true); }
        }
        if (added > 0) { GoActiveView(); ShowTransient($"已添加 {added} 个种子任务"); }
        RefreshAll();
    }

    void Sniff_Click(object sender, RoutedEventArgs e)
    {
        if (SniffBridge == null) return;
        var dialog = new SnifferWindow(SniffBridge, _coordinator, _settings) { Owner = this };
        dialog.ShowDialog(); RefreshAll();
    }
    void Resume_Click(object sender, RoutedEventArgs e)
    {
        var selected = _visibleTasks.Where(t => t.IsSelected && t.CanResumeVisible).ToList();
        if (selected.Count > 0) foreach (var t in selected) _coordinator.Resume(t);
        else _coordinator.ResumeAll();
        RefreshAll();
    }
    void Pause_Click(object sender, RoutedEventArgs e)
    {
        var selected = _visibleTasks.Where(t => t.IsSelected && t.CanPauseVisible).ToList();
        if (selected.Count > 0) foreach (var t in selected) _coordinator.Pause(t);
        else _coordinator.PauseAll();
        RefreshAll();
    }
    void Restart_Click(object sender, RoutedEventArgs e)
    {
        var selected = _visibleTasks.Where(t => t.IsSelected && t.DeletedAt == null).ToList();
        if (selected.Count == 0) return;
        if (selected.Any(t => t.Status == DownloadStatus.Downloading || t.Status == DownloadStatus.Queued))
        {
            if (!ConfirmDialog.Ask(this, "从头下载", "选中的任务正在下载或等待。从头开始会丢弃已下载的临时进度，确定继续吗？", "从头开始")) return;
        }
        foreach (var t in selected) _coordinator.Restart(t);
        RefreshAll();
    }
    void Delete_Click(object sender, RoutedEventArgs e)
    {
        var selected = _visibleTasks.Where(t => t.IsSelected && t.DeletedAt == null).ToList();
        foreach (var t in selected) _coordinator.MoveToTrash(t);
        RefreshAll();
    }
    void Restore_Click(object sender, RoutedEventArgs e)
    {
        foreach (var t in _visibleTasks.Where(t => t.IsSelected && t.IsInTrash).ToList()) _coordinator.Restore(t);
        RefreshAll();
    }
    void DeleteForever_Click(object sender, RoutedEventArgs e)
    {
        var selected = _visibleTasks.Where(t => t.IsSelected && t.IsInTrash).ToList();
        if (selected.Count == 0) return;
        if (!ConfirmDialog.Ask(this, "彻底删除记录", $"将从列表中移除 {selected.Count} 个任务记录。已经下载到磁盘上的文件会保留。", "删除记录")) return;
        string? firstError = null;
        foreach (var t in selected) { var err = _coordinator.DeleteForever(t, false); if (err != null && firstError == null) firstError = err; }
        if (firstError != null) ShowTransient(firstError, true);
        RefreshAll();
    }
    void OpenFolder_Click(object sender, RoutedEventArgs e) => TryOpenFolder(_settings.DownloadDirectory);

    void Settings_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SettingsWindow(_settings.Clone(), _coordinator) { Owner = this };
        if (dlg.ShowDialog() != true || dlg.Result == null) return;
        bool watchWasEnabled = _settings.ClipboardWatch;
        _settings = dlg.Result;
        SaveSettings();
        _coordinator.UpdateSettings(_settings);
        try { StartupManager.Apply(_settings.AutoStart); } catch { ShowTransient("暂时无法修改开机启动项，请检查安全软件或账户权限。", true); }
        try { BrowserRegistration.Apply(_settings.BrowserTakeoverEnabled); } catch { ShowTransient("浏览器接管设置已保存，但本机连接没能登记。请检查账户权限后再保存一次。", true); }
        if (!watchWasEnabled && _settings.ClipboardWatch) _lastClipboardText = ReadClipboardText();
        ApplyTouchMetrics(); RefreshAll();
    }

    // ---------- Per-task actions ----------
    static DownloadTask? TaskOf(object sender) => (sender as FrameworkElement)?.DataContext as DownloadTask;
    void PauseItem_Click(object sender, RoutedEventArgs e) { if (TaskOf(sender) is { } t) { _coordinator.Pause(t); RefreshAll(); } }
    void ResumeItem_Click(object sender, RoutedEventArgs e) { if (TaskOf(sender) is { } t) { _coordinator.Resume(t); RefreshAll(); } }
    void ExpandItem_Click(object sender, RoutedEventArgs e) { if (TaskOf(sender) is { } t) t.IsExpanded = !t.IsExpanded; }
    void OpenFile_Click(object sender, RoutedEventArgs e) { if (TaskOf(sender) is { } t) TryOpenPath(Path.Combine(t.SaveDirectory, t.FileName)); }
    void OpenContaining_Click(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        string path = Path.Combine(t.SaveDirectory, t.FileName);
        if (t.Status == DownloadStatus.Completed && File.Exists(path)) TryReveal(path); else TryOpenFolder(t.SaveDirectory);
    }
    void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        try { Clipboard.SetText(t.Url); ShowTransient("已复制下载链接"); } catch { ShowTransient("剪贴板正被其他程序占用，请稍后再试。", true); }
    }
    void ReplaceLink_Click(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        var input = InputDialog.Prompt(this, "更换下载链接", "输入新的下载链接。原来的临时进度会被丢弃，已保存的进度可能无法沿用。", t.Url);
        if (input == null) return;
        input = input.Trim();
        if (!(input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || input.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || input.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase)))
        { ShowTransient("请输入以 http、https 或 magnet 开头的链接。", true); return; }
        try { _coordinator.ReplaceLink(t, input); ShowTransient("已更换链接，将使用新地址重新下载。"); RefreshAll(); }
        catch (Exception ex) { ShowTransient(DownloadErrors.Describe(ex), true); }
    }
    void SpeedLimit_Click(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        double current = t.SpeedLimitBytesPerSec / 1048576.0;
        var input = InputDialog.Prompt(this, "单独限速", "输入这个任务的最高下载速度，单位是 MB/秒。填 0 表示不限速。", current > 0 ? current.ToString("0.##") : "0");
        if (input == null) return;
        if (!double.TryParse(input.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mb) || mb < 0 || mb > 102400)
        { ShowTransient("请输入 0 或一个大于 0 的数字，例如 2 或 0.5。", true); return; }
        _coordinator.SetTaskLimit(t, mb <= 0 ? 0 : (long)(mb * 1048576));
        ShowTransient(mb <= 0 ? "已取消这个任务的速度限制。" : $"已将这个任务限制为 {mb:0.##} MB/秒。");
    }
    void RestartItem_Click(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        if (t.Status == DownloadStatus.Downloading || t.Status == DownloadStatus.Queued)
        { if (!ConfirmDialog.Ask(this, "从头下载", "这个任务正在下载或等待。从头开始会丢弃已下载的临时进度，确定继续吗？", "从头开始")) return; }
        _coordinator.Restart(t); RefreshAll();
    }
    void TrashItem_Click(object sender, RoutedEventArgs e) { if (TaskOf(sender) is { } t) { _coordinator.MoveToTrash(t); RefreshAll(); } }
    void RestoreItem_Click(object sender, RoutedEventArgs e) { if (TaskOf(sender) is { } t) { _coordinator.Restore(t); RefreshAll(); } }
    void DeleteForeverItem_Click(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        if (!ConfirmDialog.Ask(this, "彻底删除记录", $"将移除「{t.FileName}」的任务记录。磁盘上的文件会保留。", "删除记录")) return;
        var err = _coordinator.DeleteForever(t, false); if (err != null) ShowTransient(err, true); RefreshAll();
    }
    void DeleteFileItem_Click(object sender, RoutedEventArgs e)
    {
        if (TaskOf(sender) is not { } t) return;
        if (!ConfirmDialog.Ask(this, "彻底删除并删除文件", $"将移除「{t.FileName}」的任务记录，并永久删除磁盘上已下载的文件。删除后无法从回收站恢复。", "永久删除", true)) return;
        var err = _coordinator.DeleteForever(t, true); if (err != null) ShowTransient(err, true); RefreshAll();
    }

    // ---------- Opening files ----------
    static string DescribeOpen(Exception ex)
    {
        var text = DownloadErrors.Describe(ex);
        return text.StartsWith("无法打开") ? text : "无法打开这个位置。" + text;
    }
    void TryOpenFolder(string dir)
    {
        try { if (string.IsNullOrWhiteSpace(dir)) return; Directory.CreateDirectory(dir); Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowTransient(DescribeOpen(ex), true); }
    }
    void TryOpenPath(string path)
    {
        try { if (File.Exists(path) || Directory.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); else ShowTransient("找不到这个文件。它可能已被移动、改名或删除。", true); }
        catch (Exception ex) { ShowTransient(DescribeOpen(ex), true); }
    }
    void TryReveal(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); }
        catch (Exception ex) { ShowTransient(DescribeOpen(ex), true); }
    }

    // ---------- Drag, drop and keyboard ----------
    void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    void Window_Drop(object sender, DragEventArgs e)
    {
        int added = 0;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (var file in files)
            {
                if (file.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase))
                { try { _coordinator.AddTorrentFile(file); added++; } catch (Exception ex) { ShowTransient(DescribeOpen(ex), true); } }
            }
        }
        if (e.Data.GetDataPresent(DataFormats.UnicodeText) && e.Data.GetData(DataFormats.UnicodeText) is string text)
        {
            foreach (var raw in text.Split(new[] { '\r', '\n', '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!(raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("magnet:", StringComparison.OrdinalIgnoreCase))) continue;
                try { _coordinator.AddUrl(raw); added++; } catch { }
            }
        }
        if (added > 0) { GoActiveView(); ShowTransient($"已添加 {added} 个下载任务"); }
        else ShowTransient("没有找到可以添加的下载链接或种子文件。", true);
        RefreshAll();
    }

}