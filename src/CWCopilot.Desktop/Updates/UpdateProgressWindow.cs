using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop.Updates;

public sealed class UpdateProgressWindow : Window
{
    private readonly TextBlock _message = new() { TextWrapping = TextWrapping.Wrap, FontSize = 17, Margin = new(0, 0, 0, 12) };
    private readonly TextBlock _detail = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true, Height = 6, Margin = new(0, 18, 0, 16) };
    private readonly Button _close = new() { Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 110 };
    private bool _canClose;

    public UpdateProgressWindow()
    {
        Title = UiText.Get("UpdateWindowTitle");
        Width = 540; Height = 290; MinWidth = 420; MinHeight = 250;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/CWCopilot.Desktop;component/Themes/OperatorTheme.xaml", UriKind.Relative) });
        Background = new SolidColorBrush(Color.FromRgb(8, 15, 26)); Foreground = Brushes.White;
        StackPanel body = new() { Margin = new Thickness(24) };
        body.Children.Add(_message); body.Children.Add(_detail); body.Children.Add(_progress); body.Children.Add(_close);
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _close.Content = UiText.Get("Close");
        _close.Click += (_, _) => Close();
        Closing += (_, args) => args.Cancel = !_canClose;
        Report(new(UpdateStage.WaitingForWindow));
    }

    public void Report(UpdateProgress state)
    {
        _message.Text = state.Stage switch
        {
            UpdateStage.WaitingForWindow => UiText.Get("UpdateWaitForWindow"),
            UpdateStage.Verifying => UiText.Get("UpdateVerifyInstalled"),
            UpdateStage.WaitingForInstances => UiText.Get("UpdateFileInUse"),
            UpdateStage.Installing => UiText.Get("UpdateInstalling"),
            UpdateStage.Completed => UiText.Get("UpdateRestarting"),
            _ => UiText.Get("UpdateNotCompleted")
        };
        _detail.Text = state.Stage switch
        {
            UpdateStage.WaitingForInstances => UiText.Get("UpdateWaitForInstances"),
            UpdateStage.Failed => Failure(state.Reason),
            _ => UiText.Get("UpdateKeepComputerOn")
        };
        if (state.Stage == UpdateStage.Failed)
        {
            _canClose = true; _progress.Visibility = Visibility.Collapsed; _close.Visibility = Visibility.Visible;
        }
    }

    private static string Failure(string? reason) => reason switch
    {
        "timeout" => UiText.Get("UpdateWaitTimedOut"),
        "permission" => UiText.Get("UpdateDirectoryDenied"),
        "verification" => UiText.Get("UpdateDataInvalid"),
        _ => UiText.Get("UpdateFileReplaceFailed")
    };

    public void Finish() { _canClose = true; Close(); }
}
