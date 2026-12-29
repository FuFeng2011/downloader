using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FluentWindow = Wpf.Ui.Controls.FluentWindow;
using TitleBar = Wpf.Ui.Controls.TitleBar;
using WindowBackdropType = Wpf.Ui.Controls.WindowBackdropType;
using WindowCornerPreference = Wpf.Ui.Controls.WindowCornerPreference;

namespace FufengNext.Dialogs;

internal static class DialogKit
{
    public static FluentWindow MakeWindow(string title, double width, double? height = null)
    {
        var w = new FluentWindow
        {
            Title = title, Width = width, SizeToContent = height.HasValue ? SizeToContent.Manual : SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            WindowBackdropType = WindowBackdropType.Acrylic, ExtendsContentIntoTitleBar = true, WindowCornerPreference = WindowCornerPreference.Round,
            Background = Brushes.Transparent
        };
        if (height.HasValue) w.Height = height.Value;
        w.SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        w.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
        var root = new Grid();
        root.SetResourceReference(Panel.BackgroundProperty, "WindowTintBrush");
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var bar = new TitleBar { Title = title, ShowHelp = false };
        Grid.SetRow(bar, 0); root.Children.Add(bar);
        var panel = new StackPanel { Margin = new Thickness(26, 14, 26, 24) };
        Grid.SetRow(panel, 1); root.Children.Add(panel);
        w.Content = root;
        return w;
    }

    public static TextBlock Text(string text, double size = 14, string color = "TextPrimaryBrush", bool wrap = true, FontWeight? weight = null)
    {
        var t = new TextBlock { Text = text, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, LineHeight = size >= 15 ? size * 1.55 : size * 1.55 };
        t.SetResourceReference(TextBlock.ForegroundProperty, color);
        if (weight.HasValue) t.FontWeight = weight.Value;
        return t;
    }

    public static Button Button(string text, string styleKey = "SecondaryButtonStyle")
    {
        var b = new Button { Content = text, Padding = new Thickness(18, 0, 18, 0) };
        b.Style = (Style)Application.Current.FindResource(styleKey);
        return b;
    }

    public static StackPanel Row(params UIElement[] children)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in children) p.Children.Add(c);
        return p;
    }

    public static Border Divider() { var b = new Border { Height = 1, Margin = new Thickness(0, 14, 0, 14) }; b.SetResourceReference(Border.BackgroundProperty, "DividerBrush"); return b; }
}

public sealed class InputDialog : FluentWindow
{
    readonly TextBox _input;
    string? _result;
    InputDialog(string title, string prompt, string initial)
    {
        var host = DialogKit.MakeWindow(title, 560);
        CopyLayout(host);
        var panel = (StackPanel)((Grid)Content).Children[1];
        panel.Children.Add(DialogKit.Text(prompt, 14, "TextSecondaryBrush"));
        _input = new TextBox { Text = initial, Margin = new Thickness(0, 16, 0, 0), MaxLength = 8192 };
        _input.Style = (Style)Application.Current.FindResource("FufengTextBoxStyle");
        _input.KeyDown += (_, e) => { if (e.Key == Key.Enter) Accept(); };
        panel.Children.Add(_input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        var cancel = DialogKit.Button("取消"); cancel.Margin = new Thickness(0, 0, 8, 0); cancel.IsCancel = true; cancel.Click += (_, _) => Close();
        var ok = DialogKit.Button("确定", "PrimaryButtonStyle"); ok.IsDefault = true; ok.Click += (_, _) => Accept();
        buttons.Children.Add(cancel); buttons.Children.Add(ok); panel.Children.Add(buttons);
        Loaded += (_, _) => { _input.Focus(); _input.SelectAll(); };
    }

    void CopyLayout(FluentWindow host)
    {
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowBackdropType = WindowBackdropType.Acrylic; ExtendsContentIntoTitleBar = true; WindowCornerPreference = WindowCornerPreference.Round;
        Background = Brushes.Transparent; Width = host.Width; SizeToContent = SizeToContent.Height; FontFamily = host.FontFamily;
        Title = host.Title; var c = host.Content; host.Content = null; Content = c;
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
    }
    void Accept() { _result = _input.Text; DialogResult = true; }
    public static string? Prompt(Window owner, string title, string prompt, string initial = "")
    {
        var dlg = new InputDialog(title, prompt, initial) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg._result : null;
    }
}

public sealed class ConfirmDialog : FluentWindow
{
    bool _ok;
    ConfirmDialog(string title, string message, string confirmText, bool dangerous)
    {
        var host = DialogKit.MakeWindow(title, 520);
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false;
        WindowBackdropType = WindowBackdropType.Acrylic; ExtendsContentIntoTitleBar = true; WindowCornerPreference = WindowCornerPreference.Round;
        Background = Brushes.Transparent; Width = host.Width; SizeToContent = SizeToContent.Height; FontFamily = host.FontFamily; Title = host.Title; var c = host.Content; host.Content = null; Content = c;
        SetResourceReference(Control.ForegroundProperty, "TextPrimaryBrush");
        var panel = (StackPanel)((Grid)Content).Children[1];
        panel.Children.Add(DialogKit.Text(message, 14.5, "TextSecondaryBrush"));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };
        var cancel = DialogKit.Button("取消"); cancel.Margin = new Thickness(0, 0, 8, 0); cancel.IsCancel = true; cancel.Click += (_, _) => Close();
        var ok = DialogKit.Button(confirmText, dangerous ? "DangerButtonStyle" : "PrimaryButtonStyle"); ok.IsDefault = true; ok.Click += (_, _) => { _ok = true; DialogResult = true; };
        buttons.Children.Add(cancel); buttons.Children.Add(ok); panel.Children.Add(buttons);
    }
    public static bool Ask(Window owner, string title, string message, string confirmText = "确定", bool dangerous = false)
    {
        var dlg = new ConfirmDialog(title, message, confirmText, dangerous) { Owner = owner };
        return dlg.ShowDialog() == true && dlg._ok;
    }
}
