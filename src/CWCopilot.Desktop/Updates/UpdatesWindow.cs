using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;
using CWCopilot.Storage.Updates;
using Microsoft.Win32;

namespace CWCopilot.Desktop.Updates;

public sealed class UpdatesWindow : Window, IDisposable
{
    private readonly IAgentApiClient _station;
    private readonly Func<ProductBuildIdentity> _readBuild;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly TextBlock _versions = Paragraph("");
    private readonly TextBlock _packageInfo = Paragraph("");
    private readonly TextBlock _status = Paragraph("");
    private readonly Button _install = new() { Name = "InstallUpdate", IsEnabled = false };
    private readonly Button _rollback = new() { Name = "RollbackUpdate", IsEnabled = false };
    private string? _package;
    private bool _disposed;
    private bool _busy;
    private bool _loadStarted;
    public Task LoadingCompleted { get; private set; } = Task.CompletedTask;
    public static string ButtonLabel => UiText.Get("UpdateVersionsTitle");

    public UpdatesWindow(IAgentApiClient station, Func<ProductBuildIdentity>? readBuild = null)
    {
        _station = station;
        _readBuild = readBuild ?? (() => ProductBuild.Current);
        Title = ButtonLabel; Width = 620; Height = 580; MinWidth = 440; MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/CWCopilot.Desktop;component/Themes/OperatorTheme.xaml", UriKind.Relative) });
        Background = new SolidColorBrush(Color.FromRgb(8, 15, 26)); Foreground = Brushes.White;
        StackPanel body = new() { Margin = new Thickness(22) };
        body.Children.Add(new TextBlock { Text = ButtonLabel, FontSize = 24 });
        body.Children.Add(_versions);
        body.Children.Add(Paragraph(UiText.Get("UpdateThisComputerHelp")));
        Button open = new() { Content = UiText.Get("UpdateOpenPackage"), Margin = new Thickness(0, 8, 0, 0) };
        open.Click += async (_, _) => await OpenPackageAsync().ConfigureAwait(true);
        body.Children.Add(open); body.Children.Add(_packageInfo);
        _install.Content = UiText.Get("UpdateInstallRestart");
        _install.Click += async (_, _) => await ApplyAsync(false).ConfigureAwait(true);
        body.Children.Add(_install);
        _rollback.Content = UiText.Get("UpdateRestorePrevious");
        _rollback.Margin = new Thickness(0, 10, 0, 0);
        _rollback.Click += async (_, _) => await ApplyAsync(true).ConfigureAwait(true);
        body.Children.Add(_rollback);
        body.Children.Add(Paragraph(UiText.Get("UpdateCloseInstancesHelp")));
        DockPanel layout = new();
        Border result = new() { Child = _status, Padding = new Thickness(18, 8, 18, 8), Background = new SolidColorBrush(Color.FromRgb(25, 41, 58)) };
        DockPanel.SetDock(result, Dock.Bottom); layout.Children.Add(result);
        layout.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = layout;
        Loaded += (_, _) =>
        {
            if (_loadStarted || _disposed) return;
            _loadStarted = true;
            // Даже ручной Loaded в STA-тесте должен начать await с DispatcherSynchronizationContext.
            LoadingCompleted = Dispatcher.InvokeAsync(LoadAsync).Task.Unwrap();
        };
        Closed += (_, _) => Dispose();
    }

    private async Task LoadAsync()
    {
        if (_disposed) return;
        CancellationToken token = _lifetime.Token;
        try
        {
            ProductBuildIdentity local = await Task.Run(_readBuild, token).ConfigureAwait(true);
            if (_disposed || token.IsCancellationRequested) return;
            _versions.Text = UiText.Get("UpdateThisComputer") + $": {local.Version} · {local.Sha256[..12]}";
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                AgentHealthResponse remote = await _station.GetHealthAsync(timeout.Token).ConfigureAwait(true);
                if (_disposed || token.IsCancellationRequested) return;
                string identity = string.IsNullOrEmpty(remote.BuildId) ? UiText.Get("UpdateLegacyBuildId") : remote.BuildId[..Math.Min(12, remote.BuildId.Length)];
                _versions.Text += Environment.NewLine + UiText.Get("Station") + $": {remote.ServiceVersion} · {identity}";
            }
            catch (Exception exception) when (IsError(exception))
            {
                if (_disposed || token.IsCancellationRequested) return;
                _versions.Text += Environment.NewLine + UiText.Get("UpdateStationUnavailable");
            }
            string executable = Environment.ProcessPath!;
            PreviousRelease? previous = await Task.Run(() => UpdateInstaller.FindPrevious(executable, ReleaseTrust.PublicKey), token).ConfigureAwait(true);
            if (_disposed || token.IsCancellationRequested) return;
            _rollback.IsEnabled = previous is not null && IsUnifiedBuild;
            if (previous is not null) _rollback.ToolTip = $"{previous.Version} · {previous.Sha256[..12]}";
            _status.Text = IsUnifiedBuild
                ? UiText.Get("UpdateSignatureHelp")
                : UiText.Get("UpdatePublishedExeRequired");
            string result = Path.Combine(Path.GetDirectoryName(executable)!, ".cwupdates", "last-result.json");
            if (File.Exists(result))
            {
                string jsonText = await File.ReadAllTextAsync(result, token).ConfigureAwait(true);
                if (_disposed || token.IsCancellationRequested) return;
                using var json = System.Text.Json.JsonDocument.Parse(jsonText);
                string? outcome = json.RootElement.TryGetProperty("outcome", out var outcomeElement) &&
                    outcomeElement.ValueKind == System.Text.Json.JsonValueKind.String ? outcomeElement.GetString() : null;
                _status.Text = outcome switch
                {
                    "installed" => UiText.Get("UpdateInstalledResult"),
                    "rolled-back" => UiText.Get("UpdateRolledBackResult"),
                    _ => UiText.Get("UpdateNotInstalledResult")
                };
            }
        }
        catch (Exception exception) when (IsError(exception)) { Failure(exception); }
    }

    private async Task OpenPackageAsync()
    {
        if (_busy) return;
        OpenFileDialog dialog = new() { Filter = UiText.Get("UpdateFileType") };
        if (dialog.ShowDialog(this) != true) return;
        _busy = true; _install.IsEnabled = false;
        _status.Text = UiText.Get("UpdateReadingPackage");
        try
        {
            VerifiedUpdate update = await Task.Run(() => SignedUpdatePackage.Verify(dialog.FileName, ReleaseTrust.PublicKey)).ConfigureAwait(true);
            if (_disposed) return;
            ProductBuildIdentity current = ProductBuild.Current;
            bool matches = current.Sha256.Equals(update.Manifest.BaseSha256, StringComparison.OrdinalIgnoreCase);
            bool alreadyCurrent = current.Sha256.Equals(update.Manifest.Sha256, StringComparison.OrdinalIgnoreCase);
            _package = dialog.FileName;
            _packageInfo.Text = $"{update.Manifest.BaseVersion} · {update.Manifest.BaseSha256[..12]} → {update.Manifest.Version} · {update.Manifest.Sha256[..12]}" +
                Environment.NewLine + $"{update.PackageLength / 1048576d:F2} MB";
            _install.IsEnabled = matches && !alreadyCurrent && IsUnifiedBuild;
            _status.Text = alreadyCurrent
                ? UiText.Get("UpdateAlreadyInstalled")
                : matches
                ? UiText.Get("UpdateSignatureMatches")
                : UiText.Get("UpdateWrongPackage");
        }
        catch (Exception exception) when (IsError(exception)) { _package = null; Failure(exception); }
        finally { _busy = false; }
    }

    private async Task ApplyAsync(bool rollback)
    {
        if (_busy) return;
        _busy = true;
        _status.Text = UiText.Get("UpdatePreparingRestart");
        try
        {
            try
            {
                using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                AgentStatusResponse status = await _station.GetStatusAsync(timeout.Token).ConfigureAwait(true);
                if (status.Radio.IsTransmitting || status.Activity is AgentActivity.Transmitting or AgentActivity.Stopping || status.Radio.ConnectionState == AgentDeviceConnectionState.Faulted)
                { _status.Text = UiText.Get("UpdateConfirmReceiveFirst"); return; }
            }
            catch (HttpRequestException) when (ProductLaunchContext.Profile?.Role == LaunchRole.Client) { }
            await Task.Run(() => UpdateBootstrap.Start(rollback ? null : _package, rollback)).ConfigureAwait(true);
            Close();
            Window? main = System.Windows.Application.Current?.MainWindow;
            if (Owner is not null && Owner != main) Owner.Close();
            main?.Close();
        }
        catch (Exception exception) when (IsError(exception)) { Failure(exception); }
        finally { _busy = false; }
    }

    private static bool IsUnifiedBuild => ProductBuild.IsSingleFile();
    private void Failure(Exception exception)
    {
        if (_disposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Failure(exception));
            return;
        }
        _status.Text = exception switch
        {
            CryptographicException or InvalidDataException => UiText.Get("UpdateVerificationFailed"),
            HttpRequestException or OperationCanceledException => UiText.Get("UpdateStationStateUnavailable"),
            _ => UiText.Get("UpdateInstallFailure")
        };
    }
    private static bool IsError(Exception exception) => exception is IOException or InvalidOperationException or CryptographicException or
        HttpRequestException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException or System.ComponentModel.Win32Exception;
    private static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8) };
    public void Dispose() { if (_disposed) return; _disposed = true; _lifetime.Cancel(); _lifetime.Dispose(); GC.SuppressFinalize(this); }
}
