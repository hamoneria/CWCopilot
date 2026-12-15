using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CWCopilot.Agent.Client;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

internal sealed class ServerReadyWindow : Window, IDisposable
{
    private readonly TextBlock _status = new() { FontSize = 23, Foreground = Brushes.MediumAquamarine, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _addresses = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(2) };
    private readonly LaunchProfile _profile;
    private readonly AgentApiClient _api;
    private bool _refreshing;
    private bool _closed;
    private string? _addressSignature;
    public bool RequestedHardwareSettings { get; private set; }

    public ServerReadyWindow(LaunchProfile profile)
    {
        _profile = profile;
        _api = new(_http, new Uri($"http://127.0.0.1:{profile.Port}"), ProductLaunchContext.ReadLocalToken(profile), "server-ready");
        Title = UiText.Get("ProductServerRole") + " · " + profile.Name;
        Width = 640; Height = 540; MinWidth = 480; MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(11, 16, 22)); Foreground = Brushes.White;
        DockPanel panel = new() { Margin = new Thickness(24) };
        StackPanel buttons = new(); DockPanel.SetDock(buttons, Dock.Bottom);
        AddButton(buttons, UiText.Get("ServerConfigureHardware"), () => { RequestedHardwareSettings = true; DialogResult = true; });
        AddButton(buttons, UiText.Get("ServerOpenOperator"), () => DialogResult = true);
        AddButton(buttons, UiText.Get("ServerOpenBrowser"), OpenBrowserPanel);
        AddButton(buttons, Updates.UpdatesWindow.ButtonLabel, () =>
        {
            using Updates.UpdatesWindow updates = new(_api) { Owner = this };
            updates.ShowDialog();
        });
        AddButton(buttons, UiText.Get("ServerHide"), () => DialogResult = false);
        buttons.Children.Add(Paragraph(UiText.Get("ServerKeepsRunning")));
        panel.Children.Add(buttons);
        StackPanel body = new(); body.Children.Add(_status);
        body.Children.Add(Paragraph(profile.AllowNetwork ? UiText.Get("ServerConnectHelp") :
            UiText.Format("TunnelServerHint", profile.Port.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        body.Children.Add(_addresses);
        body.Children.Add(Paragraph(UiText.Get(profile.AccessMode != LaunchAccessMode.TrustedNetwork
            ? profile.AllowNetwork ? "ServerPasswordHelp" : "TunnelAccessHelp"
            :
            profile.AllowNetwork ? "NetworkTrustedHint" : "TunnelTrustedHint")));
        panel.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
        Content = panel;
        Loaded += async (_, _) => { await RefreshAsync(); if (!_closed) _timer.Start(); };
        _timer.Tick += async (_, _) => await RefreshAsync();
        Closed += (_, _) => Dispose();
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true; _timer.Stop(); _http.Dispose();
        GC.SuppressFinalize(this);
    }

    private async Task RefreshAsync()
    {
        if (_refreshing || _closed) return;
        _refreshing = true;
        try
        {
            await _api.GetSettingsAsync();
            if (_closed) return;
            _status.Text = UiText.Get("ServerRunning");
            if (!_profile.AllowNetwork) return;
            var addresses = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(a.Address) && !a.Address.IsIPv6LinkLocal)
                    .Select(a => (Name: n.Name, Address: a.Address.ToString(), Extra: a.Address.AddressFamily == AddressFamily.InterNetworkV6 || n.Description.Contains("Hyper-V", StringComparison.OrdinalIgnoreCase))))
                .Where(a => _profile.NetworkAddress is null || a.Address == _profile.NetworkAddress).Distinct().OrderBy(a => a.Extra).ThenBy(a => a.Name).ThenBy(a => a.Address).ToArray();
            string signature = string.Join("|", addresses.Select(a => a.ToString()));
            if (_addressSignature == signature) return;
            _addressSignature = signature;
            _addresses.Children.Clear();
            StackPanel extra = new();
            foreach (var address in addresses)
            {
                string url = new UriBuilder("http", address.Address, _profile.Port).Uri.GetLeftPart(UriPartial.Authority);
                Panel target = address.Extra && _profile.NetworkAddress is null ? extra : _addresses;
                target.Children.Add(Paragraph(address.Name));
                TextBox text = new() { Text = url, IsReadOnly = true, Padding = new Thickness(8), FontSize = 16 };
                target.Children.Add(text);
                AddButton(target, UiText.Get("ServerCopyAddress"), () =>
                {
                    try { Clipboard.SetText(url); }
                    catch (System.Runtime.InteropServices.ExternalException) { text.Focus(); text.SelectAll(); }
                });
                AddButton(target, UiText.Get("ServerCopyBrowserAddress"), () =>
                {
                    string browserUrl = url + "/operator/";
                    try { Clipboard.SetText(browserUrl); }
                    catch (System.Runtime.InteropServices.ExternalException) { text.Text = browserUrl; text.Focus(); text.SelectAll(); }
                });
            }
            if (extra.Children.Count > 0) _addresses.Children.Add(new Expander { Header = UiText.Get("ServerOtherAddresses"), Content = extra, Foreground = Brushes.White, Margin = new Thickness(0, 12, 0, 8) });
            if (addresses.Length == 0) _addresses.Children.Add(Paragraph(UiText.Get("ServerWaitingNetwork")));
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or ObjectDisposedException)
        {
            if (!_closed) { _status.Text = UiText.Get("ServerUnavailable"); _addresses.Children.Clear(); _addressSignature = null; }
        }
        finally { _refreshing = false; }
    }

    private static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8), Foreground = Brushes.LightSlateGray };
    private void OpenBrowserPanel()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"http://127.0.0.1:{_profile.Port}/operator/")
            { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception) { _status.Text = UiText.Get("ServerBrowserUnavailable"); }
    }
    private static void AddButton(Panel panel, string text, Action action)
    {
        Button button = new() { Content = text, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 5, 0, 5) };
        button.Click += (_, _) => action(); panel.Children.Add(button);
    }
}
