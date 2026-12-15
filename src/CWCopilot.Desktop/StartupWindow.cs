using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop;

internal sealed class StartupWindow : Window
{
    private readonly TextBlock _status;

    public StartupWindow()
    {
        Title = "CWCopilot";
        Width = 460;
        Height = 170;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        Background = new SolidColorBrush(Color.FromRgb(24, 28, 34));

        _status = new TextBlock
        {
            Text = UiText.Get("CheckingLocalPackage"),
            Foreground = Brushes.White,
            FontSize = 15,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(24, 22, 24, 14)
        };
        ProgressBar progress = new()
        {
            IsIndeterminate = true,
            Height = 5,
            Margin = new Thickness(24, 0, 24, 24),
            Foreground = new SolidColorBrush(Color.FromRgb(45, 170, 95))
        };
        DockPanel panel = new();
        DockPanel.SetDock(progress, Dock.Bottom);
        panel.Children.Add(progress);
        panel.Children.Add(_status);
        Content = panel;
        UiLocalizer.Attach(this);
    }

    public void SetStatus(string status) => _status.Text = UiLocalizer.Translate(status);
}
