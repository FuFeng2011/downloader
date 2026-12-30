using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Text.Json;
using FufengNext.Models;
using FufengNext.Services;
using Microsoft.Win32;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;
using WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference;
using RadioButton = System.Windows.Controls.RadioButton;
using Image = System.Windows.Controls.Image;

namespace FufengNext.Dialogs;

public sealed class SettingsWindow : FluentWindow
{
    readonly AppSettings _draft;
    readonly DownloadCoordinator _coordinator;
    readonly TextBox _dir, _concurrent, _connections, _limit, _retention;
    readonly ComboBox _completion;
    readonly CheckBox _tray, _trayNotify, _autoStart, _categorize, _clipboard, _touch, _browserOn, _browserConfirm, _browserNotify, _floating;
    readonly TextBlock _error;
    public AppSettings? Result { get; private set; }

    public SettingsWindow(AppSettings draft, DownloadCoordinator coordinator)
    {
        _draft = draft; _coordinator = coordinator;
        var host = DialogKit.MakeWindow("设置", 780);
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowBackdropType = WindowBackdropType.Acrylic; ExtendsContentIntoTitleBar = true; WindowCornerPreference = WindowCornerPreference.Round;
        Background = Brushes.Transparent; Width = 780; Height = Math.Min(780, Math.Max(600, SystemParameters.WorkArea.Height - 40)); MinHeight = 580;
        FontFamily = host.FontFamily; Title = host.Title;
        var c = host.Content; host.Content = null; Content = c;
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        var panel = (StackPanel)((Grid)Content).Children[1];
        panel.Margin = new Thickness(0);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24, 6, 18, 4) };
        var tabDownload = MakeTab("下载"); var tabTasks = MakeTab("任务与回收站"); var tabWindow = MakeTab("窗口与启动"); var tabBrowser = MakeTab("浏览器接管"); var tabAbout = MakeTab("关于");
        foreach (var tab in new[] { tabDownload, tabTasks, tabWindow, tabBrowser, tabAbout }) tabs.Children.Add(tab);
        panel.Children.Add(tabs);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(22, 4, 12, 0) };
        var pages = new Grid(); scroll.Content = pages; panel.Children.Add(scroll);

        var downloadPage = new StackPanel();
        Heading(downloadPage, "下载与保存");
        var save = new StackPanel();
        var dirRow = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        dirRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _dir = MakeBox(draft.DownloadDirectory, 1000);
        dirRow.Children.Add(_dir);
        var browse = DialogKit.Button("选择…"); browse.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(browse, 1); dirRow.Children.Add(browse);
        browse.Click += (_, _) => { try { var d = new OpenFolderDialog { Title = "选择默认下载文件夹" }; if (Directory.Exists(_dir.Text)) d.InitialDirectory = _dir.Text; if (d.ShowDialog(this) == true) _dir.Text = d.FolderName; } catch { } };
        save.Children.Add(Caption("默认保存到")); save.Children.Add(dirRow);
        _concurrent = AddNumber(save, "同时下载的任务数", "可同时进行的任务数量，范围 1 至 32。", draft.MaxConcurrentTasks.ToString());
        _connections = AddNumber(save, "每个任务的连接数", "单个任务的分段连接数，范围 1 至 64。服务器不支持分段时会使用单连接。", draft.MaxConnectionsPerTask.ToString());
        _limit = AddNumber(save, "全局限速（MB/秒）", "所有任务的合计上限，填 0 表示不限速。", (draft.GlobalLimitBytesPerSec / 1048576.0).ToString("0.###", CultureInfo.InvariantCulture));
        _completion = AddCombo(save, "下载完成后", new[] { "不执行其他动作", "打开下载好的文件", "打开所在文件夹", "全部任务完成后关机（60 秒内可以取消）" }, (int)draft.CompletionAction switch { 0 => 0, 1 => 1, 2 => 2, _ => 3 });
        AddCard(downloadPage, save); pages.Children.Add(downloadPage);

        var tasksPage = new StackPanel();
        Heading(tasksPage, "任务与回收站");
        var manage = new StackPanel();
        _retention = AddNumber(manage, "回收站保留天数", "到期后只清理任务记录，已下载的文件会保留。范围 1 至 3650 天。", draft.TrashRetentionDays.ToString());
        _categorize = AddCheck(manage, "按文件类型自动归类到 Video、Music、Images、Documents、Programs、Compressed 子文件夹；关闭后直接保存到上面的目录", draft.AutoCategorize);
        _clipboard = AddCheck(manage, "监视剪贴板里的下载链接", draft.ClipboardWatch);
        AddCard(tasksPage, manage); pages.Children.Add(tasksPage);

        var windowPage = new StackPanel();
        Heading(windowPage, "窗口与启动");
        var behavior = new StackPanel();
        _tray = AddCheck(behavior, "关闭主窗口时最小化到通知区域，下载继续进行", draft.MinimizeToTrayOnClose);
        _trayNotify = AddCheck(behavior, "任务完成或失败时显示托盘提示", draft.TrayNotificationEnabled);
        _autoStart = AddCheck(behavior, "登录 Windows 后自动启动（以当前用户静默运行）", draft.AutoStart);
        _touch = AddCheck(behavior, "触控模式：加大按钮与任务之间的间距", draft.TouchMode);
        AddCard(windowPage, behavior); pages.Children.Add(windowPage);

        var browserPage = new StackPanel();
        Heading(browserPage, "浏览器接管");
        var browser = new StackPanel();
        _browserOn = AddCheck(browser, "允许浏览器把下载交给扶风下载器", draft.BrowserTakeoverEnabled);
        _browserConfirm = AddCheck(browser, "开始下载前先确认文件名、大小、保存位置和链接", draft.BrowserConfirmBeforeDownload);
        _browserNotify = AddCheck(browser, "下载结果使用独立的小窗口告知，不发送系统通知", draft.BrowserNotifications);
        _floating = AddCheck(browser, "在视频页面显示悬浮嗅探按钮", draft.ShowFloatingButton);
        var status = DialogKit.Text("浏览器扩展把下载交给本机的扶风下载器。", 12.5, "TextSecondaryBrush"); status.TextWrapping = TextWrapping.Wrap; status.Margin = new Thickness(0, 8, 0, 0); browser.Children.Add(status);
        var how = DialogKit.Text("首次使用：点「准备扩展文件」，再打开浏览器扩展页，启用开发人员模式，点「加载解压缩的扩展」并选中下面的文件夹。更新应用后，重新准备文件，并在扩展卡片上点「重新加载」。", 12.5, "TextSecondaryBrush"); how.TextWrapping = TextWrapping.Wrap; how.Margin = new Thickness(0, 6, 0, 8); browser.Children.Add(how);
        var pathBox = MakeBox(AppPaths.InstalledExtensionDirectory, 1000); pathBox.IsReadOnly = true; pathBox.Margin = new Thickness(0, 0, 0, 8); browser.Children.Add(pathBox);
        var browserActions = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        var prepare = DialogKit.Button("准备扩展文件"); prepare.Margin = new Thickness(0, 0, 8, 6);
        prepare.Click += (_, _) => { try { string installed = BrowserRegistration.StageExtension(); BrowserRegistration.Apply(true); _browserOn.IsChecked = true; pathBox.Text = installed; status.Text = "扩展文件已经更新。请在浏览器扩展页重新加载，完成后保存设置。"; } catch (Exception ex) { Fail("扩展文件没有准备好。" + DownloadErrors.Describe(ex)); } };
        var edge = DialogKit.Button("打开 Edge 扩展页"); edge.Margin = new Thickness(0, 0, 8, 6); edge.Click += (_, _) => { try { BrowserRegistration.OpenExtensions("msedge"); } catch (Exception ex) { Fail("没有打开 Edge。" + DownloadErrors.Describe(ex)); } };
        var chrome = DialogKit.Button("打开 Chrome 扩展页"); chrome.Margin = new Thickness(0, 0, 8, 6); chrome.Click += (_, _) => { try { BrowserRegistration.OpenExtensions("chrome"); } catch (Exception ex) { Fail("没有打开 Chrome。" + DownloadErrors.Describe(ex)); } };
        var folder = DialogKit.Button("打开扩展文件夹"); folder.Margin = new Thickness(0, 0, 8, 6); folder.Click += (_, _) => { try { string installed = BrowserRegistration.StageExtension(); BrowserRegistration.Apply(true); pathBox.Text = installed; System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + installed + "\"") { UseShellExecute = true }); } catch (Exception ex) { Fail("没有打开扩展文件夹。" + DownloadErrors.Describe(ex)); } };
        browserActions.Children.Add(prepare); browserActions.Children.Add(edge); browserActions.Children.Add(chrome); browserActions.Children.Add(folder); browser.Children.Add(browserActions);
        AddCard(browserPage, browser); pages.Children.Add(browserPage);

        var aboutPage = new StackPanel { Margin = new Thickness(4, 0, 4, 0) };
        var hero = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        var logo = new Image { Width = 92, Height = 92, Stretch = Stretch.Uniform, Source = LoadAppIcon() }; RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality); hero.Children.Add(logo);
        var appName = DialogKit.Text("扶风下载器", 27, "TextPrimaryBrush", false, FontWeights.SemiBold); appName.HorizontalAlignment = HorizontalAlignment.Center; appName.Margin = new Thickness(0, 10, 0, 0); hero.Children.Add(appName);
        var englishName = DialogKit.Text("Fufeng Downloader", 13, "TextSecondaryBrush", false); englishName.HorizontalAlignment = HorizontalAlignment.Center; englishName.Margin = new Thickness(0, 2, 0, 0); hero.Children.Add(englishName);
        var author = DialogKit.Text("由 扶风 制作", 14, "TextPrimaryBrush", false); author.HorizontalAlignment = HorizontalAlignment.Center; author.Margin = new Thickness(0, 14, 0, 0); hero.Children.Add(author);
        var tagline = DialogKit.Text("本地下载与浏览器媒体接管工具", 13, "TextSecondaryBrush", false); tagline.HorizontalAlignment = HorizontalAlignment.Center; tagline.Margin = new Thickness(0, 5, 0, 0); hero.Children.Add(tagline);
        var version = DialogKit.Text("当前版本：" + AppPaths.VersionDisplay, 13.5, "TextSecondaryBrush", false); version.HorizontalAlignment = HorizontalAlignment.Center; version.Margin = new Thickness(0, 12, 0, 0); hero.Children.Add(version);
        aboutPage.Children.Add(hero);
        var details = new StackPanel { Width = 590, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) };
        var infoHeading = DialogKit.Text("应用信息", 14, "TextPrimaryBrush", false, FontWeights.SemiBold); infoHeading.Margin = new Thickness(0, 0, 0, 5); details.Children.Add(infoHeading);
        string extensionVersion = BundledExtensionVersion(); if (extensionVersion.Length > 0) details.Children.Add(InfoRow("浏览器扩展", extensionVersion));
        details.Children.Add(InfoRow("GitHub", "https://github.com/FuFeng2011/downloader"));
        details.Children.Add(InfoRow("运行环境", ".NET 10 · WPF UI"));
        details.Children.Add(InfoRow("数据目录", AppPaths.DataDirectory));
        var detailsCard = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(18, 12, 18, 13), Margin = new Thickness(0, 18, 0, 0), BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Center, Child = details };
        detailsCard.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); detailsCard.SetResourceReference(Border.BorderBrushProperty, "StrokeBrush"); aboutPage.Children.Add(detailsCard);
        var aboutActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 16, 0, 0) };
        var openDownloads = DialogKit.Button("打开下载文件夹", "PrimaryButtonStyle"); openDownloads.Margin = new Thickness(0, 0, 8, 0); openDownloads.Click += (_, _) => OpenAboutFolder(draft.DownloadDirectory, "下载文件夹"); aboutActions.Children.Add(openDownloads);
        var openData = DialogKit.Button("打开数据目录"); openData.Click += (_, _) => OpenAboutFolder(AppPaths.DataDirectory, "数据目录"); aboutActions.Children.Add(openData); aboutPage.Children.Add(aboutActions);
        pages.Children.Add(aboutPage);

        _error = DialogKit.Text("", 13, "DangerBrush"); _error.Margin = new Thickness(26, 4, 26, 0); _error.Visibility = Visibility.Collapsed; panel.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 26, 16) };
        var cancel = DialogKit.Button("取消"); cancel.Margin = new Thickness(0, 0, 8, 0); cancel.IsCancel = true; cancel.Click += (_, _) => Close();
        var saveButton = DialogKit.Button("保存设置", "PrimaryButtonStyle"); saveButton.Click += (_, _) => Save();
        buttons.Children.Add(cancel); buttons.Children.Add(saveButton); panel.Children.Add(buttons);

        void ShowPage(StackPanel page) { foreach (UIElement child in pages.Children) child.Visibility = ReferenceEquals(child, page) ? Visibility.Visible : Visibility.Collapsed; bool about = ReferenceEquals(page, aboutPage); saveButton.Visibility = about ? Visibility.Collapsed : Visibility.Visible; cancel.Content = about ? "关闭" : "取消"; scroll.ScrollToTop(); _error.Visibility = Visibility.Collapsed; }
        tabDownload.Checked += (_, _) => ShowPage(downloadPage);
        tabTasks.Checked += (_, _) => ShowPage(tasksPage);
        tabWindow.Checked += (_, _) => ShowPage(windowPage);
        tabBrowser.Checked += (_, _) => ShowPage(browserPage);
        tabAbout.Checked += (_, _) => ShowPage(aboutPage);
        tabDownload.IsChecked = true;
        Loaded += (_, _) => { try { Activate(); } catch { } };
    }

    static RadioButton MakeTab(string text)
    {
        var tab = new RadioButton { Content = text, GroupName = "SettingsTabs", MinWidth = 92 };
        tab.Style = (Style)Application.Current.FindResource("PillStyle"); return tab;
    }
    static ImageSource? LoadAppIcon()
    {
        try { var decoder = new IconBitmapDecoder(new Uri("pack://application:,,,/FufengNext;component/Assets/fufeng.ico", UriKind.Absolute), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); return decoder.Frames.OrderByDescending(f => f.PixelWidth).First(); }
        catch { return null; }
    }
    static string BundledExtensionVersion()
    {
        try { using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppPaths.ExtensionDirectory, "manifest.json"))); return doc.RootElement.GetProperty("version").GetString() ?? ""; }
        catch { return ""; }
    }
    static Grid InfoRow(string label, string value)
    {
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) }; row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = DialogKit.Text(label, 13, "TextSecondaryBrush", false); row.Children.Add(left);
        var right = DialogKit.Text(value, 13, "TextPrimaryBrush", false); right.TextTrimming = TextTrimming.CharacterEllipsis; right.ToolTip = value; Grid.SetColumn(right, 1); row.Children.Add(right); return row;
    }
    void OpenAboutFolder(string path, string title)
    {
        try { string full = Path.GetFullPath(path); Directory.CreateDirectory(full); System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + full + "\"") { UseShellExecute = true }); }
        catch (Exception ex) { Fail("没有打开" + title + "。" + DownloadErrors.Describe(ex)); }
    }
    static void Heading(Panel p, string s) { var t = DialogKit.Text(s, 15, "TextPrimaryBrush", false, FontWeights.SemiBold); t.Margin = new Thickness(2, 12, 0, 2); p.Children.Add(t); }
    static TextBlock Caption(string s) { var t = DialogKit.Text(s, 13, "TextSecondaryBrush"); t.Margin = new Thickness(0, 4, 0, 6); return t; }
    static void AddCard(Panel p, UIElement content)
    {
        var b = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 10, 16, 12), Margin = new Thickness(0, 4, 0, 4), BorderThickness = new Thickness(1), Child = content };
        b.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush"); b.SetResourceReference(Border.BorderBrushProperty, "StrokeBrush"); p.Children.Add(b);
    }
    static TextBox MakeBox(string text, int max)
    {
        var t = new TextBox { Text = text, MaxLength = max, MinHeight = 40, VerticalContentAlignment = VerticalAlignment.Center };
        t.Style = (Style)Application.Current.FindResource("FufengTextBoxStyle"); return t;
    }
    static TextBox AddNumber(Panel p, string title, string help, string value)
    {
        var cap = DialogKit.Text(title + "　" + help, 13, "TextSecondaryBrush"); cap.Margin = new Thickness(0, 6, 0, 6); p.Children.Add(cap);
        var box = MakeBox(value, 24); box.Margin = new Thickness(0, 0, 0, 6); box.Width = 200; box.HorizontalAlignment = HorizontalAlignment.Left; p.Children.Add(box); return box;
    }
    static ComboBox AddCombo(Panel p, string title, string[] options, int selected)
    {
        var cap = DialogKit.Text(title, 13, "TextSecondaryBrush"); cap.Margin = new Thickness(0, 6, 0, 6); p.Children.Add(cap);
        var cb = new ComboBox { ItemsSource = options, SelectedIndex = Math.Clamp(selected, 0, options.Length - 1), MinHeight = 40, MinWidth = 280, Padding = new Thickness(10, 6, 8, 6), Foreground = (Brush)Application.Current.FindResource("TextPrimaryBrush"), Background = (Brush)Application.Current.FindResource("InputBrush") };
        cb.Margin = new Thickness(0, 0, 0, 6); p.Children.Add(cb); return cb;
    }
    static CheckBox AddCheck(Panel p, string text, bool value)
    {
        var c = new CheckBox { Content = text, IsChecked = value, Margin = new Thickness(0, 6, 0, 6) };
        c.Style = (Style)Application.Current.FindResource("FufengCheckBoxStyle"); p.Children.Add(c); return c;
    }
    void Fail(string s, Control? focus = null) { _error.Text = s; _error.Visibility = Visibility.Visible; focus?.Focus(); }
    void Save()
    {
        if (!int.TryParse(_concurrent.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var concurrent) || concurrent is < 1 or > 32) { Fail("同时下载的任务数需要是 1 到 32 之间的整数。", _concurrent); return; }
        if (!int.TryParse(_connections.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var connections) || connections is < 1 or > 64) { Fail("每个任务的连接数需要是 1 到 64 之间的整数。", _connections); return; }
        if (!double.TryParse(_limit.Text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) || double.IsNaN(mb) || double.IsInfinity(mb) || mb < 0 || mb > 102400) { Fail("全局限速需要填 0 到 102400 之间的数字。0 表示不限速。", _limit); return; }
        if (!int.TryParse(_retention.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var retention) || retention is < 1 or > 3650) { Fail("回收站保留天数需要是 1 到 3650 之间的整数。", _retention); return; }
        string dir = _dir.Text.Trim();
        if (dir.Length == 0) { Fail("请填写默认下载位置。", _dir); return; }
        try { dir = Path.GetFullPath(Environment.ExpandEnvironmentVariables(dir)); } catch { Fail("保存位置看起来不是有效的文件夹路径。请重新选择。", _dir); return; }
        if (dir.IndexOfAny(Path.GetInvalidPathChars()) >= 0) { Fail("保存位置里含有不能使用的字符。请重新选择。", _dir); return; }
        var r = _draft.Clone();
        r.DownloadDirectory = dir; r.MaxConcurrentTasks = concurrent; r.MaxConnectionsPerTask = connections; r.GlobalLimitBytesPerSec = (long)Math.Round(mb * 1048576); r.TrashRetentionDays = retention;
        r.CompletionAction = _completion.SelectedIndex switch { 1 => CompletionAction.OpenFile, 2 => CompletionAction.OpenFolder, 3 => CompletionAction.Shutdown, _ => CompletionAction.None };
        r.MinimizeToTrayOnClose = _tray.IsChecked == true; r.TrayNotificationEnabled = _trayNotify.IsChecked == true; r.AutoStart = _autoStart.IsChecked == true; r.TouchMode = _touch.IsChecked == true;
        r.AutoCategorize = _categorize.IsChecked == true; r.ClipboardWatch = _clipboard.IsChecked == true;
        r.BrowserTakeoverEnabled = _browserOn.IsChecked == true; r.BrowserConfirmBeforeDownload = _browserConfirm.IsChecked == true; r.BrowserNotifications = _browserNotify.IsChecked == true; r.ShowFloatingButton = _floating.IsChecked == true;
        Result = r; DialogResult = true;
    }
}