using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using TitleBar = Wpf.Ui.Controls.TitleBar;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;
using WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference;
namespace FufengNext.Dialogs;

public sealed class ShutdownCountdownWindow : FluentWindow
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly TextBlock _remaining;
    int _seconds = 60;
    public ShutdownCountdownWindow()
    {
        var host = DialogKit.MakeWindow("全部下载完成", 500);
        WindowStartupLocation = WindowStartupLocation.CenterScreen; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = true; Topmost = true;
        WindowBackdropType = WindowBackdropType.Acrylic; ExtendsContentIntoTitleBar = true; WindowCornerPreference = WindowCornerPreference.Round;
        Background = Brushes.Transparent; Width = host.Width; SizeToContent = SizeToContent.Height; FontFamily = host.FontFamily; Title = host.Title;
        var c = host.Content; host.Content = null; Content = c;
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        var panel = (StackPanel)((Grid)Content).Children[1];
        panel.Children.Add(DialogKit.Text("所有任务都已经结束。电脑将在下面的倒计时结束后关机。", 15));
        _remaining = DialogKit.Text("还有 60 秒关机", 28, "AccentForegroundBrush", false, FontWeights.SemiBold);
        _remaining.Margin = new Thickness(0, 18, 0, 4); panel.Children.Add(_remaining);
        panel.Children.Add(DialogKit.Text("改变主意时，点击取消。也可以直接关闭这个窗口，电脑不会关机。", 13.5, "TextSecondaryBrush"));
        var cancel = DialogKit.Button("取消关机，继续使用电脑", "PrimaryButtonStyle"); cancel.Margin = new Thickness(0, 24, 0, 0); cancel.HorizontalAlignment = HorizontalAlignment.Left; cancel.Click += (_, _) => Close();
        cancel.IsCancel = true; panel.Children.Add(cancel);
        _timer.Tick += (_, _) =>
        {
            _seconds--; _remaining.Text = $"还有 {Math.Max(0, _seconds)} 秒关机";
            if (_seconds > 0) return;
            _timer.Stop();
            try { Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { UseShellExecute = false, CreateNoWindow = true }); Close(); }
            catch { _remaining.Text = "未能发起关机"; MessageBox.Show("没能发起关机。请检查系统是否允许当前用户关机，或手动关闭电脑。", "扶风下载器", MessageBoxButton.OK, MessageBoxImage.Warning); Close(); }
        };
        Closed += (_, _) => _timer.Stop();
        Loaded += (_, _) => _timer.Start();
    }
}
