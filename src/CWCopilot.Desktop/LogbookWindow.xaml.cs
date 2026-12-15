using System.Windows;
using System.Windows.Input;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;
using Microsoft.Win32;

namespace CWCopilot.Desktop;

public partial class LogbookWindow : Window, IDisposable
{
    private readonly LogbookManagementViewModel _viewModel;
    private bool _disposed;

    public LogbookWindow(IAgentApiClient agent, bool readOnly = false)
    {
        InitializeComponent();
        _viewModel = new LogbookManagementViewModel(agent, readOnly);
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Closed += OnClosed;
        Closing += OnClosing;
        UiLocalizer.Attach(this);
    }

    private async void OnLoaded(object sender, RoutedEventArgs eventArgs) =>
        await _viewModel.LoadAsync().ConfigureAwait(true);

    private void OnClosed(object? sender, EventArgs eventArgs) => Dispose();

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs eventArgs)
    {
        if (_viewModel.IsEditing && MessageBox.Show(this, UiText.Get("LogManageDiscardPrompt"),
                UiText.Get("LogbookWindowTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) != MessageBoxResult.Yes) eventArgs.Cancel = true;
    }

    private async void OnSearch(object sender, RoutedEventArgs eventArgs) => await _viewModel.SearchAsync().ConfigureAwait(true);
    private async void OnRefresh(object sender, RoutedEventArgs eventArgs) => await _viewModel.LoadAsync().ConfigureAwait(true);
    private async void OnPrevious(object sender, RoutedEventArgs eventArgs) => await _viewModel.MovePageAsync(-1).ConfigureAwait(true);
    private async void OnNext(object sender, RoutedEventArgs eventArgs) => await _viewModel.MovePageAsync(1).ConfigureAwait(true);
    private async void OnSearchKeyDown(object sender, KeyEventArgs eventArgs)
    {
        if (eventArgs.Key != Key.Enter) return;
        eventArgs.Handled = true;
        await _viewModel.SearchAsync().ConfigureAwait(true);
    }
    private void OnEdit(object sender, RoutedEventArgs eventArgs) => _viewModel.BeginEdit();
    private void OnCancelEdit(object sender, RoutedEventArgs eventArgs) => _viewModel.CancelEdit();
    private async void OnSave(object sender, RoutedEventArgs eventArgs) => await _viewModel.SaveEditAsync().ConfigureAwait(true);
    private async void OnDelete(object sender, RoutedEventArgs eventArgs)
    {
        if (_viewModel.SelectedRecord is not { } selected) return;
        if (MessageBox.Show(this, UiText.Format("LogManageDeletePrompt", selected.Callsign, selected.StartedAtUtc.UtcDateTime),
                UiText.Get("LogbookWindowTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question,
                MessageBoxResult.No) == MessageBoxResult.Yes)
            await _viewModel.DeleteSelectedAsync().ConfigureAwait(true);
    }
    private async void OnImport(object sender, RoutedEventArgs eventArgs)
    {
        OpenFileDialog dialog = new() { Filter = "ADIF (*.adi;*.adif)|*.adi;*.adif", Title = UiText.Get("LogManageImport") };
        if (dialog.ShowDialog(this) != true) return;
        if (MessageBox.Show(this, UiText.Get("LogManageImportPrompt"), UiText.Get("LogbookWindowTitle"),
                MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK)
            await _viewModel.ImportAsync(dialog.FileName).ConfigureAwait(true);
    }
    private async void OnExport(object sender, RoutedEventArgs eventArgs)
    {
        SaveFileDialog dialog = new()
        {
            Filter = "ADIF (*.adi)|*.adi",
            DefaultExt = ".adi",
            FileName = "cwcopilot-export.adi",
            Title = UiText.Get("LogManageExport")
        };
        if (dialog.ShowDialog(this) == true) await _viewModel.ExportAsync(dialog.FileName).ConfigureAwait(true);
    }
    private async void OnBackup(object sender, RoutedEventArgs eventArgs) => await _viewModel.BackupAsync().ConfigureAwait(true);
    private async void OnRestore(object sender, RoutedEventArgs eventArgs)
    {
        if (BackupList.SelectedItem is not LogbookBackup backup) return;
        if (MessageBox.Show(this, UiText.Format("LogManageRestorePrompt", backup.CreatedAtUtc.UtcDateTime),
                UiText.Get("LogbookWindowTitle"), MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes)
            await _viewModel.RestoreAsync(backup).ConfigureAwait(true);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _viewModel.Dispose();
        GC.SuppressFinalize(this);
    }
}
