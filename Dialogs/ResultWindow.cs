using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FufengNext.Models;
using FufengNext.Services;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using TitleBar = Wpf.Ui.Controls.TitleBar;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;
using WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference;

namespace FufengNext.Dialogs;

public sealed class ResultWindow : FluentWindow
{
    readonly DownloadTask _task;
    readonly DownloadCoordinator _coordinator;
    readonly Action<DownloadTask>? _onRetry;

    public ResultWindow(DownloadTask task, bool success, DownloadCoordinator coordinator, bool standalone = false, Action<DownloadTask>? onRetry = null)
    {
        _task = task; _coordinator = coordinator; _onRetry = onRetry;
        var host = DialogKit.MakeWindow(success ? "下载完成" : "下载遇到问题", 500);
        WindowStartupLocation = standalone ? WindowStartupLocation.Manual : WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; MinHeight = 0;
        if (standalone) { ShowActivated = false; Topmost = true; }
        WindowBackdropType = WindowBackdropType.Acrylic; ExtendsContentIntoTitleBar = true; WindowCornerPreference = WindowCornerPreference.Round;
        Background = Brushes.Transparent; Width = host.Width; SizeToContent = SizeToContent.Height; FontFamily = host.FontFamily; Title = host.Title;
        var c = host.Content; host.Content = null; Content = c;
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        var panel = (StackPanel)((Grid)Content).Children[1];
        panel.Children.Add(DialogKit.Text(success ? "文件已经下载好了。" : "这次没有下载完成，任务仍保留在列表里。", 20, "TextPrimaryBrush", true, FontWeights.SemiBold));
        panel.Children.Add(DialogKit.Text(task.FileName, 14, "TextSecondaryBrush"));
        if (!success && !string.IsNullOrWhiteSpace(task.Error))
        {
            var err = new Border { CornerRadius = new CornerRadius(7), Padding = new Thickness(14, 12, 14, 12), Margin = new Thickness(0, 16, 0, 0) };
            err.SetResourceReference(Border.BackgroundProperty, "DangerSoftBrush");
            var msg = DialogKit.Text(task.Error, 13.5, "DangerBrush");
            err.Child = msg; panel.Children.Add(err);
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        Button close = DialogKit.Button("关闭"); close.IsCancel = true; close.Click += (_, _) => Close();
        if (success)
        {
            Button folder = DialogKit.Button("打开文件夹"); folder.Margin = new Thickness(0, 0, 8, 0); folder.Click += (_, _) => { OpenFolder(); Close(); };
            Button file = DialogKit.Button("打开文件", "PrimaryButtonStyle"); file.Margin = new Thickness(0, 0, 8, 0); file.Click += (_, _) => { OpenFile(); Close(); };
            row.Children.Add(folder); row.Children.Add(file); row.Children.Add(close);
        }
        else
        {
            Button folder = DialogKit.Button("打开文件夹"); folder.Margin = new Thickness(0, 0, 8, 0); folder.Click += (_, _) => { OpenFolder(); Close(); };
            Button retry = DialogKit.Button("重试", "PrimaryButtonStyle"); retry.Margin = new Thickness(0, 0, 8, 0);
            retry.Click += (_, _) => { try { _coordinator.Resume(_task); _onRetry?.Invoke(_task); } catch { } Close(); };
            row.Children.Add(folder); row.Children.Add(retry); row.Children.Add(close);
        }
        panel.Children.Add(row);
        Loaded += (_, _) => { if (!standalone) { try { Activate(); } catch { } } };
        if (standalone)
        {
            void Position() { var area = SystemParameters.WorkArea; Left = Math.Max(area.Left + 10, area.Right - ActualWidth - 18); Top = Math.Max(area.Top + 10, area.Bottom - ActualHeight - 18); }
            Loaded += (_, _) => Position(); SizeChanged += (_, _) => { if (IsLoaded) Position(); };
        }
    }

    void OpenFile() { try { var path = Path.Combine(_task.SaveDirectory, _task.FileName); if (File.Exists(path)) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); else OpenFolder(); } catch { } }
    void OpenFolder()
    {
        try
        {
            var dir = _task.SaveDirectory;
            if (!string.IsNullOrWhiteSpace(_task.FileName) && File.Exists(Path.Combine(dir, _task.FileName)) && _task.IsNotInTrash)
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + Path.Combine(dir, _task.FileName) + "\"") { UseShellExecute = true });
            else if (Directory.Exists(dir))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch { }
    }
}
