using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Agent;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;
using Microsoft.Win32;

namespace CWCopilot.Desktop;

internal sealed partial class LaunchProfilesWindow
{
    private bool _backupBusy;
    private ProfileBackupService CreateBackupService() => new(
        Path.GetDirectoryName(_store.DirectoryPath)!, StationSessionStore.ValidateAutomation);

    private async Task ExportProfileAsync()
    {
        LaunchProfile? profile = _catalog.Profiles.FirstOrDefault(item => item.Id == _draft?.Id);
        if (profile is null) { _status.Text = UiText.Get("ProfileBackupSaveFirst"); return; }
        await RunBackupAsync(async () =>
        {
            ProfileBackupService service = CreateBackupService();
            ProfileBackupArchive archive = await Task.Run(() => service.CaptureAsync(profile));
            if (!ConfirmBackup(archive, importing: false)) return;
            SaveFileDialog picker = new()
            {
                Title = UiText.Get("ProfileBackupCreate"),
                Filter = UiText.Get("ProfileBackupFilter"),
                DefaultExt = ".cwprofile",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = "CWCopilot-profile.cwprofile"
            };
            if (picker.ShowDialog(this) != true) return;
            await Task.Run(() => service.WriteAsync(archive, picker.FileName));
            _status.Text = UiText.Get("ProfileBackupSaved");
        });
    }

    private async Task ImportProfileAsync()
    {
        OpenFileDialog picker = new()
        {
            Title = UiText.Get("ProfileBackupOpen"),
            Filter = UiText.Get("ProfileBackupFilter"),
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true) return;
        await RunBackupAsync(async () =>
        {
            ProfileBackupService service = CreateBackupService();
            ProfileBackupArchive archive = await Task.Run(() => service.ReadAsync(picker.FileName));
            if (!ConfirmBackup(archive, importing: true)) return;
            int port = FreePort();
            LaunchProfile profile = await Task.Run(() => service.ImportAsync(archive, _store, _catalog.Revision, port));
            _catalog = _store.Load();
            _profiles.ItemsSource = _catalog.Profiles;
            _profiles.SelectedItem = profile;
            _startup.IsChecked = false;
            _status.Text = UiText.Get(profile.Role == LaunchRole.Client ? "ProfileBackupImportedClient" : "ProfileBackupImportedStation");
        });
    }

    private async Task RunBackupAsync(Func<Task> action)
    {
        if (_backupBusy) return;
        _backupBusy = true;
        _status.Text = UiText.Get("ProfileBackupWorking");
        IsEnabled = false;
        try { await action(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
        { _status.Text = UiText.Get("ProfileBackupFailed"); }
        finally { IsEnabled = true; _backupBusy = false; }
    }

    private bool ConfirmBackup(ProfileBackupArchive archive, bool importing)
    {
        Window preview = CreateBackupPreview(archive, importing);
        preview.Owner = this;
        return preview.ShowDialog() == true;
    }

    internal Window CreateBackupPreview(ProfileBackupArchive archive, bool importing)
    {
        string role = UiText.Get(archive.Role == LaunchRole.Client ? "ProductClientRole" : archive.Role == LaunchRole.Server ? "ProductServerRole" : "ProductLocalRole");
        string purpose = UiText.Get(archive.Training ? "ProductTrainingMode" : "ProfileBackupHardware");
        string content = UiText.Format("ProfileBackupSummary", archive.Name, role, purpose,
            archive.CreatedAtUtc.ToLocalTime(), archive.StationCount, archive.ContactCount) + "\n\n" +
            UiText.Get(archive.Role == LaunchRole.Client ? "ProfileBackupClientScope" : "ProfileBackupStationScope") + "\n\n" +
            UiText.Get("ProfileBackupExclusions") + "\n\n" +
            UiText.Get(importing ? "ProfileBackupImportSafety" : "ProfileBackupPrivate");
        if (archive.ServerUrl is { } address) content += "\n\n" + UiText.Get("ProductServerAddress") + "\n" + address;
        // Предпросмотр остаётся отзывчивым, пока основное окно защищено от повторного запуска операции.
        Window preview = new()
        {
            Title = UiText.Get(importing ? "ProfileBackupOpen" : "ProfileBackupCreate"),
            Width = 620,
            Height = 580,
            MinWidth = 420,
            MinHeight = 360,
            Background = Background,
            Foreground = Foreground,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        preview.Resources.MergedDictionaries.Add(new ResourceDictionary
        { Source = new Uri("/CWCopilot.Desktop;component/Themes/OperatorTheme.xaml", UriKind.Relative) });
        Grid layout = new() { Margin = new Thickness(20) };
        layout.RowDefinitions.Add(new()); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = content, TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, FontSize = 14 }
        });
        WrapPanel actions = new() { HorizontalAlignment = HorizontalAlignment.Right };
        Button cancel = new() { Content = UiText.Get("ProductCancel"), IsCancel = true, Margin = new Thickness(0, 8, 8, 0) };
        Button confirm = new() { Content = UiText.Get(importing ? "ProfileBackupImportNew" : "ProfileBackupChooseFile"), IsDefault = true, Margin = new Thickness(0, 8, 0, 0) };
        confirm.Click += (_, _) => preview.DialogResult = true;
        actions.Children.Add(cancel); actions.Children.Add(confirm);
        Grid.SetRow(actions, 1); layout.Children.Add(actions); preview.Content = layout;
        preview.SourceInitialized += (_, _) =>
        {
            Rect area = DesktopWindowWorkArea.Get(this);
            preview.MinWidth = Math.Min(preview.MinWidth, area.Width); preview.MinHeight = Math.Min(preview.MinHeight, area.Height);
            preview.Width = Math.Min(preview.Width, area.Width); preview.Height = Math.Min(preview.Height, area.Height);
        };
        return preview;
    }
}
