using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Settings;
using Microsoft.Win32;

namespace CWCopilot.Desktop;

internal sealed partial class LaunchProfilesWindow : Window
{
    private readonly LaunchProfileStore _store;
    private LaunchProfileCatalog _catalog;
    private readonly ListBox _profiles = new() { Name = "LaunchProfileList", DisplayMemberPath = "Name", MinWidth = 170 };
    private readonly TextBox _name = new() { Name = "LaunchProfileName" };
    private readonly ComboBox _role = new() { ItemsSource = new[] { UiText.Get("ProductLocalRole"), UiText.Get("ProductServerRole"), UiText.Get("ProductClientRole") } };
    private readonly CheckBox _training = new() { Content = UiText.Get("ProductTrainingMode") };
    private readonly CheckBox _host = new() { Content = UiText.Get("ProductHostRoom") };
    private readonly RadioButton _tunnel = new() { Content = UiText.Get("ProductTunnelOnly") };
    private readonly RadioButton _network = new() { Content = UiText.Get("ProductAllowNetwork") };
    private readonly TextBlock _firstProfile = new() { Text = UiText.Get("ProductFirstProfile"), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.MediumAquamarine, Margin = new Thickness(0, 0, 10, 8) };
    private readonly Button _newProfile;
    private readonly TextBlock _networkHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.MediumAquamarine, Margin = new Thickness(0, 6, 0, 6) };
    private readonly CheckBox _monitor = new() { Content = UiText.Get("ProductMonitorMode") };
    private readonly CheckBox _alerts = new() { Content = UiText.Get("ServerAlerts") };
    private readonly CheckBox _autoRx = new() { Content = UiText.Get("AutomaticReceive") };
    private readonly CheckBox _startup = new() { Content = UiText.Get("ProductAutostart") };
    private readonly TextBox _port = new();
    private readonly TextBox _server = new() { Name = "LaunchServerAddress" };
    private readonly TextBox _browserHost = new() { Name = "LaunchBrowserHost" };
    private readonly CheckBox _rustDesk = new() { Content = UiText.Get("RustDeskCompatibility") };
    private readonly TextBox _room = new();
    private readonly PasswordBox _code = new() { MaxLength = 256 };
    private readonly PasswordBox _monitorPassword = new() { MaxLength = 256 };
    private readonly ComboBox _access = new() { ItemsSource = new[] { UiText.Get("AccessPassword"), UiText.Get("AccessTrusted"), UiText.Get("AccessTokenAdvanced") }, SelectedIndex = 0 };
    private readonly ComboBox _networkAddress = new() { DisplayMemberPath = "Label", SelectedValuePath = "Address", ItemsSource = NetworkChoices() };
    private readonly CheckBox _networkMonitor = new() { Content = UiText.Get("AccessNetworkMonitor") };
    private readonly TextBlock _accessHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSlateGray, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Expander _advanced = new() { Header = UiText.Get("AccessAdvanced"), Foreground = Brushes.White };
    private bool _selectingDraft;
    private readonly Expander _networkAdvanced = new() { Header = UiText.Get("NetworkAdvanced"), Foreground = Brushes.White };
    private readonly TextBlock _roleHint = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSlateGray };
    private LaunchAccessMode AccessMode => _access.SelectedIndex switch { 1 => LaunchAccessMode.TrustedNetwork, 2 => LaunchAccessMode.Token, _ => LaunchAccessMode.Password };
    private sealed record NetworkChoice(string Address, string Label);
    private static NetworkChoice[] NetworkChoices() => new[] { new NetworkChoice("", UiText.Get("NetworkAny")) }.Concat(NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses
            .Where(a => a.Address.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6 && !IPAddress.IsLoopback(a.Address) && !a.Address.IsIPv6LinkLocal)
            .Select(a => new NetworkChoice(a.Address.ToString(), n.Name + " · " + a.Address)))
        ).ToArray();
    private readonly TextBlock _status = new() { Name = "LaunchProfileStatus", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
    private LaunchProfile? _draft;
    private readonly Dictionary<Control, FrameworkElement> _fields = [];
    public LaunchProfile? SelectedProfile { get; private set; }

    public LaunchProfilesWindow(LaunchProfileStore store)
        : this(store, null)
    {
    }

    public LaunchProfilesWindow(LaunchProfileStore store, string? selectedProfileId)
    {
        _store = store;
        _catalog = store.Load();
        Title = UiText.Get("ProductProfilesTitle");
        Width = 840; Height = 720; MinWidth = 640; MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/CWCopilot.Desktop;component/Themes/OperatorTheme.xaml", UriKind.Relative)
        });
        Background = new SolidColorBrush(Color.FromRgb(11, 16, 22)); Foreground = Brushes.White;
        Grid layout = new() { Background = Background };
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new());
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        TextBlock heading = new() { Text = UiText.Get("ProductProfilesHeading"), FontSize = 25, Margin = new Thickness(0, 0, 0, 16) };
        layout.Children.Add(heading);
        Grid content = new(); Grid.SetRow(content, 1);
        content.ColumnDefinitions.Add(new() { Width = new GridLength(210) }); content.ColumnDefinitions.Add(new());
        StackPanel left = new();
        _profiles.MinHeight = 160; _profiles.MaxHeight = 280;
        _profiles.Background = new SolidColorBrush(Color.FromRgb(20, 28, 37));
        _profiles.Foreground = Brushes.White;
        _profiles.BorderBrush = Brushes.SlateGray;
        left.Children.Add(_firstProfile);
        left.Children.Add(_profiles);
        _newProfile = AddButton(left, UiText.Get("ProductNewProfile"), StartNewProfile);
        AddButton(left, UiText.Get("ProductCreateRoom"), () => SelectDraft(new LaunchProfile
        { Name = UiText.Get("ProductTrainingRoom"), Training = true, HostsTrainingRoom = true, Port = FreePort(), AccessMode = LaunchAccessMode.TrustedNetwork }));
        AddButton(left, UiText.Get("ProductJoinRoom"), () => SelectDraft(new LaunchProfile
        { Name = UiText.Get("ProductTrainingStation"), Training = true, Port = FreePort(), RoomUrl = "http://127.0.0.1:7310", AccessMode = LaunchAccessMode.Password }));
        AddButton(left, UiText.Get("ProfileBackupCreate"), async () => await ExportProfileAsync());
        AddButton(left, UiText.Get("ProfileBackupOpen"), async () => await ImportProfileAsync());
        string legacyRoot = CWCopilotDataPaths.Resolve(AppContext.BaseDirectory).MachineRoot;
        if (StationDataImporter.HasStation(legacyRoot))
            AddButton(left, UiText.Get("ProductImportStation"), () => ImportStation(legacyRoot));
        content.Children.Add(new ScrollViewer
        {
            Content = left,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        StackPanel fields = new() { Margin = new Thickness(20, 0, 0, 0) };
        AddField(fields, UiText.Get("ProductProfileName"), _name);
        AddField(fields, UiText.Get("ProductApplicationRole"), _role);
        fields.Children.Add(_roleHint);
        StackPanel networkAdvanced = new();
        _networkAdvanced.Content = networkAdvanced;
        fields.Children.Add(_training); fields.Children.Add(_host);
        AddField(fields, UiText.Get("ProductServerPort"), _port);
        AddField(fields, UiText.Get("ProductServerAddress"), _server);
        AddField(fields, UiText.Get("ProductRoomAddress"), _room);
        fields.Children.Add(_rustDesk);
        fields.Children.Add(_tunnel);
        fields.Children.Add(_network);
        fields.Children.Add(_networkHint);
        AddField(networkAdvanced, UiText.Get("AccessNetworkInterface"), _networkAddress);
        AddField(networkAdvanced, UiText.Get("BrowserAdditionalHost"), _browserHost);
        AddButton(networkAdvanced, UiText.Get("RefreshNetwork"), RefreshNetworkChoices);
        AddField(fields, UiText.Get("AccessMethod"), _access);
        AddField(fields, UiText.Get("AccessSecret"), _code);
        AddField(networkAdvanced, UiText.Get("AccessMonitorPassword"), _monitorPassword);
        networkAdvanced.Children.Add(_networkMonitor);
        fields.Children.Add(_networkAdvanced);
        fields.Children.Add(_accessHint);
        StackPanel advanced = new();
        AddButton(advanced, UiText.Get("AccessShowToken"), () =>
        {
            string? secret = _draft is null ? null : ProductLaunchContext.ReadToken(_draft);
            MessageBox.Show(this, secret ?? UiText.Get("ProductSaveForCode"), UiText.Get("ProductConnectionCodeTitle"));
        });
        AddButton(advanced, UiText.Get("AccessShowMonitorToken"), () =>
        {
            string? secret = _draft is null ? null : ProductLaunchContext.ReadToken(_draft);
            MessageBox.Show(this, secret is null ? UiText.Get("ProductSaveServerFirst") : ProductLaunchContext.CreateMonitorToken(secret), UiText.Get("ProductMonitorCodeTitle"));
        });
        _advanced.Content = advanced;
        fields.Children.Add(_advanced);
        fields.Children.Add(_monitor); fields.Children.Add(_autoRx); fields.Children.Add(_alerts); fields.Children.Add(_startup);
        foreach (Control checkBox in new Control[] { _training, _host, _tunnel, _network, _monitor, _autoRx, _alerts, _startup, _networkMonitor, _rustDesk })
        {
            checkBox.Foreground = Brushes.White;
            checkBox.Margin = new Thickness(0, 8, 0, 2);
        }
        TextBlock hint = new()
        {
            Text = UiText.Get("ProductProfileScope"),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.LightSlateGray,
            Margin = new Thickness(0, 12, 0, 0)
        };
        fields.Children.Add(hint);
        ScrollViewer scroll = new() { Content = fields, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(scroll, 1); content.Children.Add(scroll); layout.Children.Add(content);
        StackPanel footer = new() { Margin = new Thickness(0, 10, 0, 0) };
        footer.Children.Add(new ScrollViewer
        {
            Content = _status,
            MaxHeight = 72,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        StackPanel actions = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        AddButton(actions, UiText.Get("ProductCancel"), () => { DialogResult = false; });
        AddButton(actions, UiText.Get("ProductSaveOpen"), SaveAndOpen);
        footer.Children.Add(actions); Grid.SetRow(footer, 2); layout.Children.Add(footer);
        Content = new Border { Background = Background, Padding = new Thickness(18), Child = layout };
        _profiles.ItemsSource = _catalog.Profiles;
        _profiles.SelectionChanged += (_, _) => { if (_profiles.SelectedItem is LaunchProfile p) SelectDraft(p); };
        if (_catalog.Profiles.Length > 0) _profiles.SelectedItem = _catalog.Profiles.FirstOrDefault(p => p.Id == (selectedProfileId ?? _catalog.SelectedId)) ?? _catalog.Profiles[0];
        else StartNewProfile();
        _role.SelectionChanged += (_, _) =>
        {
            if (!_selectingDraft && _role.SelectedIndex != (int)LaunchRole.Local &&
                _draft is { Role: LaunchRole.Local, Training: false } && AccessMode == LaunchAccessMode.TrustedNetwork &&
                !_catalog.Profiles.Any(profile => profile.Id == _draft.Id))
                _access.SelectedIndex = 0;
            RefreshFields();
        };
        _port.TextChanged += (_, _) => RefreshFields();
        _networkAddress.DropDownOpened += (_, _) => RefreshNetworkChoices();
        _networkAddress.SelectionChanged += (_, _) => RefreshFields();
        _monitor.Checked += (_, _) => RefreshFields();
        _monitor.Unchecked += (_, _) => RefreshFields();
        _training.Checked += (_, _) => RefreshFields(); _training.Unchecked += (_, _) => RefreshFields();
        _host.Checked += (_, _) => RefreshFields(); _host.Unchecked += (_, _) => RefreshFields();
        _network.Checked += (_, _) => RefreshFields(); _network.Unchecked += (_, _) => RefreshFields();
        _access.SelectionChanged += (_, _) => RefreshFields();
        _room.TextChanged += (_, _) => RefreshFields();
        _server.TextChanged += (_, _) => RefreshFields();
        _rustDesk.Checked += (_, _) => RefreshFields();
        _rustDesk.Unchecked += (_, _) => RefreshFields();
        SourceInitialized += (_, _) =>
        {
            Rect area = DesktopWindowWorkArea.Get(Owner ?? this);
            MinWidth = Math.Min(MinWidth, area.Width); MinHeight = Math.Min(MinHeight, area.Height);
            Width = Math.Min(Width, area.Width); Height = Math.Min(Height, area.Height);
        };
        RefreshFields();
        Closing += (_, args) => { if (_backupBusy) args.Cancel = true; };
    }

    private void StartNewProfile()
    {
        LaunchProfile profile = new() { Name = UiText.Get("ProductMyStation"), AccessMode = LaunchAccessMode.TrustedNetwork };
        if (_catalog.Profiles.Any(p => p.Role != LaunchRole.Client && p.Port == profile.Port))
            profile = profile with { Port = FreePort() };
        SelectDraft(profile);
    }

    private void SelectDraft(LaunchProfile profile)
    {
        _selectingDraft = true;
        _draft = profile;
        if (_profiles.SelectedItem is LaunchProfile selected && selected.Id != profile.Id)
            _profiles.SelectedItem = null;
        bool first = _catalog.Profiles.Length == 0;
        _firstProfile.Visibility = first ? Visibility.Visible : Visibility.Collapsed;
        _profiles.Visibility = first ? Visibility.Collapsed : Visibility.Visible;
        _newProfile.Visibility = first && !profile.Training ? Visibility.Collapsed : Visibility.Visible;
        _access.SelectedIndex = profile.AccessMode switch { LaunchAccessMode.TrustedNetwork => 1, LaunchAccessMode.Token => 2, _ => 0 };
        _networkAddress.SelectedValue = profile.NetworkAddress ?? "";
        if (_networkAddress.SelectedIndex < 0 && profile.NetworkAddress is not null)
        {
            _networkAddress.ItemsSource = NetworkChoices().Append(new NetworkChoice(profile.NetworkAddress, profile.NetworkAddress + " · " + UiText.Get("NetworkUnavailable"))).ToArray();
            _networkAddress.SelectedValue = profile.NetworkAddress;
            _networkAdvanced.IsExpanded = true;
        }
        _networkMonitor.IsChecked = profile.NetworkMonitorOnly;
        _browserHost.Text = profile.BrowserHostName ?? "";
        _monitorPassword.Password = "";
        _name.Text = profile.Name; _role.SelectedIndex = (int)profile.Role;
        _rustDesk.IsChecked = profile.RustDeskCompatibilityRelay is true;
        _training.IsChecked = profile.Training; _host.IsChecked = profile.HostsTrainingRoom;
        _autoRx.IsChecked = profile.AutomaticReceive;
        _alerts.IsChecked = profile.ServerAlerts;
        _tunnel.IsChecked = !profile.AllowNetwork;
        _network.IsChecked = profile.AllowNetwork; _monitor.IsChecked = profile.MonitorOnly;
        _port.Text = profile.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _server.Text = profile.ServerUrl; _room.Text = profile.RoomUrl ?? ""; _code.Password = "";
        _startup.IsEnabled = true;
        _startup.IsChecked = false;
        _startup.ToolTip = null;
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            _startup.IsChecked = key?.GetValue("CWCopilot-" + profile.Id) is not null;
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            _startup.IsEnabled = false;
            _startup.ToolTip = UiText.Get("WindowsStartupUnavailable");
        }
        _selectingDraft = false;
        _status.Text = UiText.Get(_startup.IsEnabled ? "ProductSaveHint" : "WindowsStartupUnavailable");
        RefreshFields();
    }

    private void SaveAndOpen()
    {
        try
        {
            if (_draft is null || !int.TryParse(_port.Text, out int port)) throw new InvalidDataException(UiText.Get("ProductPortRequired"));
            bool training = _training.IsChecked == true;
            if (_catalog.Profiles.Any(p => p.Id == _draft.Id) && training != _draft.Training)
                throw new InvalidOperationException(UiText.Get("ProductSeparateEnvironment"));
            LaunchProfile saved = _draft with
            {
                Name = _name.Text.Trim(),
                Role = (LaunchRole)_role.SelectedIndex,
                Training = training,
                HostsTrainingRoom = training && _role.SelectedIndex != (int)LaunchRole.Client && _host.IsChecked == true,
                AllowNetwork = _role.SelectedIndex != (int)LaunchRole.Client && _network.IsChecked == true,
                ServerAlerts = !training && _role.SelectedIndex != (int)LaunchRole.Client && _alerts.IsChecked == true,
                AutomaticReceive = !training && _role.SelectedIndex != (int)LaunchRole.Client &&
                    (_role.SelectedIndex == (int)LaunchRole.Server || _monitor.IsChecked != true) && _autoRx.IsChecked == true,
                MonitorOnly = _role.SelectedIndex != (int)LaunchRole.Server && _monitor.IsChecked == true,
                Port = port,
                ServerUrl = _server.Text.Trim(),
                RustDeskCompatibilityRelay = (_role.SelectedIndex == (int)LaunchRole.Client ||
                    training && _host.IsChecked != true) && _rustDesk.IsChecked == true,
                RoomUrl = _room.Text.Trim(),
                AccessMode = AccessMode,
                NetworkAddress = string.IsNullOrWhiteSpace(_networkAddress.SelectedValue as string) ? null : (string)_networkAddress.SelectedValue,
                NetworkMonitorOnly = _networkMonitor.IsChecked == true,
                BrowserHostName = LaunchProfileStore.NormalizeBrowserHostName(_browserHost.Text),
                RoomCredentialId = AccessMode == _draft.AccessMode ? _draft.RoomCredentialId : null,
                MonitorCredentialId = AccessMode == _draft.AccessMode ? _draft.MonitorCredentialId : null
            };
            LaunchProfileStore.Validate(saved);
            bool localRoom = saved.Training && !saved.HostsTrainingRoom && saved.Role != LaunchRole.Client &&
                saved.RustDeskCompatibilityRelay is not true &&
                Uri.TryCreate(saved.RoomUrl, UriKind.Absolute, out Uri? roomUri) && roomUri.IsLoopback &&
                _catalog.Profiles.Any(p => p.Training && p.HostsTrainingRoom && p.Port == roomUri.Port);
            bool localClient = saved.Role == LaunchRole.Client && saved.RustDeskCompatibilityRelay is not true && new Uri(saved.ServerUrl).IsLoopback &&
                _catalog.Profiles.Any(p => p.Role != LaunchRole.Client && p.Port == new Uri(saved.ServerUrl).Port);
            bool needsSecret = saved.Role != LaunchRole.Client || (saved.Role == LaunchRole.Client && !localClient) || saved.AllowNetwork ||
                (saved.Training && !saved.HostsTrainingRoom && !localRoom);
            if (needsSecret && saved.AccessMode != LaunchAccessMode.TrustedNetwork &&
                _code.Password.Length == 0 && saved.RoomCredentialId is null)
                throw new InvalidOperationException(UiText.Get("AccessPasswordRequired"));
            string? priorLocalToken = ProductLaunchContext.ReadLocalToken(_draft);
            if (_code.Password.Length > 0)
            {
                if (saved.AccessMode == LaunchAccessMode.Token && _code.Password.Length < 32) throw new InvalidDataException(UiText.Get("ProductCodeLength"));
                string credential = Guid.NewGuid().ToString("N");
                ProductLaunchContext.Credentials.Save(credential, _code.Password);
                saved = saved with { RoomCredentialId = credential };
            }
            if (_monitorPassword.Password.Length > 0)
            {
                if (_monitorPassword.Password == _code.Password ||
                    (saved.RoomCredentialId is { } mainId && _monitorPassword.Password == ProductLaunchContext.Credentials.Read(mainId)))
                    throw new InvalidOperationException(UiText.Get("AccessPasswordsDiffer"));
                string id = Guid.NewGuid().ToString("N");
                ProductLaunchContext.Credentials.Save(id, _monitorPassword.Password);
                saved = saved with { MonitorCredentialId = id };
            }
            if (saved.Role != LaunchRole.Client && saved.LocalCredentialId is null)
            {
                string id = ProductLaunchContext.CreateCredential();
                if (priorLocalToken is not null) ProductLaunchContext.Credentials.Save(id, priorLocalToken);
                saved = saved with { LocalCredentialId = id };
            }
            if (saved.RoomCredentialId is { } mainCredential && saved.MonitorCredentialId is { } monitorCredential &&
                ProductLaunchContext.Credentials.Read(mainCredential) == ProductLaunchContext.Credentials.Read(monitorCredential))
                throw new InvalidOperationException(UiText.Get("AccessPasswordsDiffer"));
            _catalog = _store.Save(_catalog with
            {
                SelectedId = saved.Id,
                Profiles = [.. _catalog.Profiles.Where(p => p.Id != saved.Id), saved]
            });
            if (_startup.IsEnabled)
            {
                try
                {
                    using RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                    string valueName = "CWCopilot-" + saved.Id;
                    if (_startup.IsChecked == true)
                        key.SetValue(valueName, $"\"{Path.Combine(AppContext.BaseDirectory, "CWCopilot.exe")}\" --launch-profile {saved.Id} {(saved.Role == LaunchRole.Server ? "--background" : "")} --data-root \"{ProductLaunchContext.Root}\"");
                    else key.DeleteValue(valueName, throwOnMissingValue: false);
                }
                catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    _startup.IsEnabled = false;
                    _status.Text = UiText.Get("WindowsStartupUnavailable");
                    return;
                }
            }
            SelectedProfile = saved; DialogResult = true;
        }
        catch (System.ComponentModel.Win32Exception)
        { _status.Text = UiText.Get("SecretStoreUnavailable"); }
        catch (Exception exception) when (exception is IOException or InvalidDataException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        { _status.Text = UiText.DescribeFailure(exception); }
    }

    private void ImportStation(string sourceRoot)
    {
        try
        {
            LaunchProfile profile = new() { Name = UiText.Get("ProductImportedStation"), Port = FreePort() };
            StationDataImporter.Import(sourceRoot, ProductLaunchContext.ServerPaths(profile).MachineRoot);
            _catalog = _store.Save(_catalog with { Profiles = [.. _catalog.Profiles, profile] });
            _profiles.ItemsSource = _catalog.Profiles;
            _profiles.SelectedItem = profile;
            _status.Text = UiText.Get("ProductImportComplete");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException)
        { _status.Text = UiText.DescribeFailure(exception); }
    }

    internal static int FreePort()
    {
        using TcpListener listener = new(IPAddress.Loopback, 0); listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
    private void RefreshNetworkChoices()
    {
        string selected = _networkAddress.SelectedValue as string ?? "";
        var choices = NetworkChoices();
        if (!choices.Any(c => c.Address == selected)) choices = [.. choices, new NetworkChoice(selected, selected + " · " + UiText.Get("NetworkUnavailable"))];
        _networkAddress.ItemsSource = choices;
        _networkAddress.SelectedValue = selected;
    }

    private void RefreshFields()
    {
        if (!_fields.ContainsKey(_access)) return;
        bool client = _role.SelectedIndex == (int)LaunchRole.Client;
        bool training = _training.IsChecked == true;
        _roleHint.Text = UiText.Get(client ? "RoleClientHint" : _role.SelectedIndex == (int)LaunchRole.Server ? "RoleServerHint" : "RoleLocalHint");
        _networkAdvanced.Visibility = client ? Visibility.Collapsed : Visibility.Visible;
        _fields[_port].Visibility = client ? Visibility.Collapsed : Visibility.Visible;
        _fields[_server].Visibility = client ? Visibility.Visible : Visibility.Collapsed;
        _fields[_room].Visibility = training && !client && _host.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        bool localRoom = training && !client && _host.IsChecked != true && _rustDesk.IsChecked != true &&
            Uri.TryCreate(_room.Text, UriKind.Absolute, out Uri? roomUri) && roomUri.IsLoopback &&
            _catalog.Profiles.Any(p => p.Training && p.HostsTrainingRoom && p.Port == roomUri.Port);
        bool network = !client && _network.IsChecked == true;
        _tunnel.Visibility = client ? Visibility.Collapsed : Visibility.Visible;
        _networkHint.Visibility = client && _rustDesk.IsChecked != true ? Visibility.Collapsed : Visibility.Visible;
        _networkHint.Text = client ? UiText.Get("TunnelClientHint") :
            network ? (_networkAddress.SelectedItem as NetworkChoice)?.Label ?? UiText.Get("NetworkAny") :
            UiText.Format("TunnelServerHint", _port.Text);
        _rustDesk.Visibility = client || training && _host.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        bool localClient = client && _rustDesk.IsChecked != true && Uri.TryCreate(_server.Text, UriKind.Absolute, out Uri? serverUri) && serverUri.IsLoopback &&
            _catalog.Profiles.Any(p => p.Role != LaunchRole.Client && p.Port == serverUri.Port);
        bool remote = (client && !localClient) || network || (training && !client && _host.IsChecked != true && !localRoom);
        _fields[_networkAddress].Visibility = network ? Visibility.Visible : Visibility.Collapsed;
        bool configureAccess = remote || !client;
        _fields[_access].Visibility = configureAccess ? Visibility.Visible : Visibility.Collapsed;
        _fields[_code].Visibility = configureAccess && AccessMode != LaunchAccessMode.TrustedNetwork ? Visibility.Visible : Visibility.Collapsed;
        _fields[_monitorPassword].Visibility = network && AccessMode == LaunchAccessMode.Password ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)((StackPanel)_fields[_code]).Children[0]).Text = UiText.Get(AccessMode == LaunchAccessMode.Token ? "AccessTokenAdvanced" : "AccessPassword");
        _networkMonitor.Visibility = network && AccessMode == LaunchAccessMode.TrustedNetwork ? Visibility.Visible : Visibility.Collapsed;
        _advanced.Visibility = configureAccess && AccessMode == LaunchAccessMode.Token ? Visibility.Visible : Visibility.Collapsed;
        _accessHint.Text = UiText.Get(AccessMode != LaunchAccessMode.TrustedNetwork ? "AccessPasswordHint" :
            !client && !network ? "TunnelTrustedHint" :
            remote ? "NetworkTrustedHint" : "AccessLocalAutomatic");
        _host.Visibility = training && !client ? Visibility.Visible : Visibility.Collapsed;
        _network.Visibility = client ? Visibility.Collapsed : Visibility.Visible;
        _alerts.Visibility = client || training ? Visibility.Collapsed : Visibility.Visible;
        _autoRx.Visibility = client || training || _role.SelectedIndex != (int)LaunchRole.Server && _monitor.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
        _monitor.Visibility = _role.SelectedIndex == (int)LaunchRole.Server ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AddField(Panel panel, string label, Control control)
    {
        StackPanel field = new();
        field.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 10, 0, 5), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.LightSlateGray });
        control.Padding = new Thickness(8);
        if (control is TextBox or PasswordBox)
        {
            control.Background = new SolidColorBrush(Color.FromRgb(20, 28, 37));
            control.Foreground = Brushes.White;
            control.BorderBrush = Brushes.SlateGray;
        }
        field.Children.Add(control); panel.Children.Add(field); _fields.Add(control, field);
    }
    private static Button AddButton(Panel panel, string label, Action action)
    {
        Button button = new() { Content = label, Padding = new Thickness(12, 8, 12, 8), Margin = new Thickness(0, 8, 6, 0) };
        button.Click += (_, _) => action(); panel.Children.Add(button);
        return button;
    }
}
