using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Desktop.Localization;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

internal sealed class ConnectionSettingsWindow : Window
{
    private readonly DesktopConnectionSettingsStore _settingsStore;
    private readonly WindowsCredentialManagerStore _credentialStore;
    private readonly ComboBox _stationProfile;
    private readonly TextBox _stationName;
    private readonly Button _deleteProfile;
    private readonly RadioButton _localMode;
    private readonly RadioButton _remoteMode;
    private readonly TextBox _agentUrl;
    private readonly PasswordBox _accessToken;
    private readonly CheckBox _trustedNetwork;
    private readonly CheckBox _rustDeskRelay;
    private readonly TextBlock _credentialStatus;
    private readonly TextBlock _status;
    private readonly Button _save;
    private readonly List<DesktopStationProfile> _profiles = [];
    private readonly Dictionary<string, string> _pendingTokens =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _credentialsToDelete =
        new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedProfileId;
    private bool _changingProfile;

    public ConnectionSettingsWindow(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        CWCopilotDataPaths dataPaths = DesktopInstanceContext.ResolveDataPaths(baseDirectory);
        _settingsStore = new DesktopConnectionSettingsStore(
            Path.Combine(dataPaths.UserSettingsDirectory, "desktop-connection.json"));
        _credentialStore = new WindowsCredentialManagerStore(
            DesktopStartupConfiguration.RemoteCredentialPrefix);

        Title = UiText.Get("ConnectionWindowTitle");
        Width = 560;
        Height = 810;
        MinWidth = 520;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(11, 16, 22));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");

        _stationProfile = new ComboBox
        {
            Padding = new Thickness(9, 7, 9, 7),
            DisplayMemberPath = nameof(StationProfileChoice.Name),
            Background = Brushes.White,
            Foreground = new SolidColorBrush(Color.FromRgb(23, 33, 43)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(52, 70, 86))
        };
        Style profileItemStyle = new(typeof(ComboBoxItem));
        profileItemStyle.Setters.Add(new Setter(
            ForegroundProperty,
            new SolidColorBrush(Color.FromRgb(23, 33, 43))));
        profileItemStyle.Setters.Add(new Setter(BackgroundProperty, Brushes.White));
        _stationProfile.ItemContainerStyle = profileItemStyle;
        _stationProfile.SelectionChanged += OnStationProfileChanged;
        _stationName = CreateTextBox(string.Empty);
        Button addProfile = new()
        {
            Content = UiText.Get("Add"),
            Padding = new Thickness(12, 7, 12, 7),
            Background = new SolidColorBrush(Color.FromRgb(39, 55, 70)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0)
        };
        addProfile.Click += OnAddProfileClick;
        _deleteProfile = new Button
        {
            Content = UiText.Get("Delete"),
            Padding = new Thickness(12, 7, 12, 7),
            Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(75, 50, 55)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0)
        };
        _deleteProfile.Click += OnDeleteProfileClick;

        _localMode = new RadioButton
        {
            Content = UiText.Get("LocalAgentOption"),
            Foreground = Brushes.White,
            Margin = new Thickness(0, 5, 0, 7),
            IsChecked = true
        };
        _remoteMode = new RadioButton
        {
            Content = UiText.Get("RemoteAgentOption"),
            Foreground = Brushes.White,
            Margin = new Thickness(0, 0, 0, 7)
        };
        _localMode.Checked += OnModeChanged;
        _remoteMode.Checked += OnModeChanged;

        _agentUrl = CreateTextBox("http://127.0.0.1:7310");
        _accessToken = new PasswordBox
        {
            Padding = new Thickness(9, 7, 9, 7),
            Background = new SolidColorBrush(Color.FromRgb(14, 21, 29)),
            Foreground = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(52, 70, 86))
        };
        _trustedNetwork = new CheckBox
        {
            Content = UiText.Get("TrustedNetworkOption"),
            Foreground = Brushes.White,
            Margin = new Thickness(0, 10, 0, 2)
        };
        _trustedNetwork.Checked += OnModeChanged;
        _trustedNetwork.Unchecked += OnModeChanged;
        _rustDeskRelay = new CheckBox
        {
            Content = UiText.Get("RustDeskCompatibility"),
            Foreground = Brushes.White,
            Margin = new Thickness(0, 12, 0, 5)
        };
        _credentialStatus = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(145, 163, 181)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 0)
        };
        _status = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(229, 181, 103)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 14, 0, 0)
        };
        _save = new Button
        {
            Content = UiText.Get("SaveAndConnect"),
            Padding = new Thickness(18, 10, 18, 10),
            Background = new SolidColorBrush(Color.FromRgb(21, 154, 112)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            IsDefault = true
        };
        _save.Click += OnSaveClick;
        Button cancel = new()
        {
            Content = UiText.Get("Cancel"),
            Padding = new Thickness(18, 10, 18, 10),
            Margin = new Thickness(10, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(45, 57, 68)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            IsCancel = true
        };
        cancel.Click += (_, _) => DialogResult = false;
        StackPanel content = new() { Margin = new Thickness(24) };
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("ConnectionNodes"),
            FontSize = 24,
            FontWeight = FontWeights.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("ConnectionNodeExplanation"),
            Foreground = new SolidColorBrush(Color.FromRgb(145, 163, 181)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 15)
        });
        Grid profileRow = new();
        profileRow.ColumnDefinitions.Add(new ColumnDefinition());
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        profileRow.Children.Add(_stationProfile);
        StackPanel profileActions = new()
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(profileActions, 1);
        profileActions.Children.Add(addProfile);
        profileActions.Children.Add(_deleteProfile);
        profileRow.Children.Add(profileActions);
        content.Children.Add(profileRow);
        content.Children.Add(CreateLabel(
            UiText.Get("ConnectionNodeName"),
            new Thickness(0, 12, 0, 4)));
        content.Children.Add(_stationName);
        content.Children.Add(CreateLabel(
            UiText.Get("AgentLocation"),
            new Thickness(0, 16, 0, 4)));
        content.Children.Add(_localMode);
        content.Children.Add(_remoteMode);
        content.Children.Add(CreateLabel(UiText.Get("AgentAddress")));
        content.Children.Add(_agentUrl);
        content.Children.Add(CreateLabel(
            UiText.Get("AccessToken"),
            new Thickness(0, 12, 0, 4)));
        content.Children.Add(_accessToken);
        content.Children.Add(_credentialStatus);
        content.Children.Add(_trustedNetwork);
        content.Children.Add(_rustDeskRelay);
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("ConnectionTransportHint"),
            Foreground = new SolidColorBrush(Color.FromRgb(145, 163, 181)),
            TextWrapping = TextWrapping.Wrap
        });
        content.Children.Add(_status);
        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        actions.Children.Add(_save);
        actions.Children.Add(cancel);
        content.Children.Add(actions);
        Content = content;

        Loaded += OnLoaded;
        UiLocalizer.Attach(this);
        UpdateMode();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            DesktopConnectionSettings settings = await _settingsStore.LoadAsync()
                .ConfigureAwait(true);
            _profiles.Clear();
            _profiles.AddRange(settings.StationProfiles ?? []);
            RefreshProfileChoices(settings.StationProfileId);
            if (settings.RequiresAgentReconfiguration)
            {
                _status.Text = UiText.Get("LegacySimulationConnectionRequiresReconfiguration");
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            _status.Text = UiText.DescribeFailure(exception);
        }
    }

    private void OnModeChanged(object sender, RoutedEventArgs e) => UpdateMode();

    private void OnStationProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_changingProfile || _stationProfile.SelectedItem is not StationProfileChoice choice)
        {
            return;
        }

        CaptureCurrentProfile();
        RefreshProfileChoices(choice.Id);
    }

    private void OnAddProfileClick(object sender, RoutedEventArgs e)
    {
        CaptureCurrentProfile();
        string id = $"station-{Guid.NewGuid():N}"[..20];
        string name = BuildUniqueProfileName();
        _profiles.Add(new DesktopStationProfile(id, name));
        RefreshProfileChoices(id);
    }

    private void OnDeleteProfileClick(object sender, RoutedEventArgs e)
    {
        if (_selectedProfileId is null)
        {
            return;
        }
        if (_profiles.Count <= 1)
        {
            _status.Text = UiText.Get("ConnectionCannotDeleteOnly");
            return;
        }

        DesktopStationProfile profile = _profiles.First(item =>
            item.Id.Equals(_selectedProfileId, StringComparison.OrdinalIgnoreCase));
        if (MessageBox.Show(
                this,
                UiText.Format("ConnectionDeleteBody", profile.Name),
                UiText.Get("ConnectionDeleteTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(profile.CredentialId))
        {
            _credentialsToDelete.Add(profile.CredentialId);
        }
        _pendingTokens.Remove(profile.Id);
        _profiles.Remove(profile);
        RefreshProfileChoices(_profiles[0].Id);
    }

    private void UpdateMode()
    {
        bool remote = _remoteMode.IsChecked == true;
        _agentUrl.IsEnabled = remote;
        _trustedNetwork.IsEnabled = remote;
        _accessToken.IsEnabled =
            remote && _trustedNetwork.IsChecked != true;
        _rustDeskRelay.IsEnabled = remote;
        if (!remote)
        {
            _agentUrl.Text = DesktopConnectionSettings.DefaultLocalAgentUrl;
        }
        _deleteProfile.IsEnabled = true;
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        _save.IsEnabled = false;
        _status.Text = string.Empty;
        try
        {
            CaptureCurrentProfile();
            if (_selectedProfileId is null)
            {
                throw new InvalidDataException(UiText.Get("SelectConnectionNode"));
            }

            DesktopStationProfile selected = _profiles.First(profile =>
                profile.Id.Equals(_selectedProfileId, StringComparison.OrdinalIgnoreCase));
            DesktopConnectionSettings settings = DesktopConnectionSettingsStore.Validate(new(
                selected.Mode,
                selected.AgentUrl,
                selected.RustDeskCompatibilityRelay,
                selected.CredentialId,
                selected.TrustedNetworkMode,
                selected.Id,
                selected.Name,
                _profiles.ToArray()));
            foreach (DesktopStationProfile profile in settings.StationProfiles ?? [])
            {
                if (profile.Mode != DesktopConnectionMode.Remote || profile.TrustedNetworkMode)
                {
                    continue;
                }

                string credentialId = profile.CredentialId ??
                    throw new InvalidDataException(
                        UiText.Format("ConnectionNodeCredentialMissing", profile.Name));
                bool hasPending = _pendingTokens.TryGetValue(profile.Id, out string? pendingToken);
                if (hasPending && pendingToken!.Length < 32)
                {
                    throw new InvalidDataException(
                        UiText.Format("ConnectionNodeTokenTooShort", profile.Name));
                }
                if (!hasPending && !_credentialStore.Exists(credentialId))
                {
                    throw new InvalidDataException(
                        UiText.Format("ConnectionNodeTokenRequired", profile.Name));
                }
            }

            foreach ((string profileId, string token) in _pendingTokens)
            {
                DesktopStationProfile profile = settings.StationProfiles!.First(item =>
                    item.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
                _credentialStore.Save(profile.CredentialId!, token);
            }
            await _settingsStore.SaveAsync(settings).ConfigureAwait(true);
            foreach (string credentialId in _credentialsToDelete)
            {
                _credentialStore.Delete(credentialId);
            }
            DialogResult = true;
            Close();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _status.Text = UiText.DescribeFailure(exception);
            _save.IsEnabled = true;
        }
    }

    private void RefreshProfileChoices(string selectedId)
    {
        _changingProfile = true;
        try
        {
            _stationProfile.ItemsSource = _profiles
                .Select(static profile => new StationProfileChoice(profile.Id, profile.Name))
                .ToArray();
            _stationProfile.SelectedItem = ((IEnumerable<StationProfileChoice>)
                    _stationProfile.ItemsSource)
                .First(item => item.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _changingProfile = false;
        }
        ApplyProfile(selectedId);
    }

    private void ApplyProfile(string profileId)
    {
        DesktopStationProfile profile = _profiles.First(item =>
            item.Id.Equals(profileId, StringComparison.OrdinalIgnoreCase));
        _changingProfile = true;
        try
        {
            _selectedProfileId = profile.Id;
            _stationName.Text = profile.Name;
            _localMode.IsChecked = profile.Mode == DesktopConnectionMode.Local;
            _remoteMode.IsChecked = profile.Mode == DesktopConnectionMode.Remote;
            _agentUrl.Text = profile.AgentUrl;
            _rustDeskRelay.IsChecked = profile.RustDeskCompatibilityRelay;
            _trustedNetwork.IsChecked = profile.TrustedNetworkMode;
            _accessToken.Clear();
            bool hasCredential = !string.IsNullOrWhiteSpace(profile.CredentialId) &&
                _credentialStore.Exists(profile.CredentialId);
            _credentialStatus.Text = _pendingTokens.ContainsKey(profile.Id)
                ? UiText.Get("CredentialPendingSave")
                : hasCredential
                    ? UiText.Get("CredentialAlreadySaved")
                    : profile.Mode == DesktopConnectionMode.Remote && !profile.TrustedNetworkMode
                        ? UiText.Get("CredentialNotSaved")
                        : UiText.Get("CredentialNotRequired");
        }
        finally
        {
            _changingProfile = false;
        }
        UpdateMode();
    }

    private void CaptureCurrentProfile()
    {
        if (_changingProfile || _selectedProfileId is null)
        {
            return;
        }

        int index = _profiles.FindIndex(profile =>
            profile.Id.Equals(_selectedProfileId, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return;
        }

        DesktopStationProfile existing = _profiles[index];
        DesktopConnectionMode mode = _remoteMode.IsChecked == true
            ? DesktopConnectionMode.Remote
            : DesktopConnectionMode.Local;
        bool remote = mode == DesktopConnectionMode.Remote;
        bool trusted = remote && _trustedNetwork.IsChecked == true;
        string credentialId = existing.CredentialId ?? BuildCredentialId(existing.Id);
        string token = _accessToken.Password.Trim();
        if (token.Length > 0)
        {
            _pendingTokens[existing.Id] = token;
            _accessToken.Clear();
        }
        if (!remote || trusted)
        {
            _pendingTokens.Remove(existing.Id);
        }
        _profiles[index] = existing with
        {
            Name = _stationName.Text.Trim(),
            Mode = mode,
            AgentUrl = remote
                ? _agentUrl.Text.Trim()
                : DesktopConnectionSettings.DefaultLocalAgentUrl,
            RustDeskCompatibilityRelay = remote && _rustDeskRelay.IsChecked == true,
            CredentialId = remote && !trusted ? credentialId : null,
            TrustedNetworkMode = trusted,
            RequiresAgentReconfiguration = false
        };
    }

    private string BuildUniqueProfileName()
    {
        string baseName = UiText.Get("NewConnectionNode");
        for (int number = 1; number <= 32; number++)
        {
            string candidate = number == 1 ? baseName : $"{baseName} {number}";
            if (_profiles.All(profile =>
                    !profile.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }
        return UiText.Format("ConnectionNodeNumber", _profiles.Count + 1);
    }

    private static string BuildCredentialId(string profileId) =>
        profileId.Equals("default", StringComparison.OrdinalIgnoreCase)
            ? DesktopStartupConfiguration.RemoteCredentialId
            : $"agent-access-{profileId}";

    private static TextBlock CreateLabel(
        string text,
        Thickness? margin = null) => new()
        {
            Text = text,
            Foreground = new SolidColorBrush(Color.FromRgb(145, 163, 181)),
            Margin = margin ?? new Thickness(0, 0, 0, 4)
        };

    private static TextBox CreateTextBox(string text) => new()
    {
        Text = text,
        Padding = new Thickness(9, 7, 9, 7),
        Background = new SolidColorBrush(Color.FromRgb(14, 21, 29)),
        Foreground = Brushes.White,
        BorderBrush = new SolidColorBrush(Color.FromRgb(52, 70, 86))
    };

    private sealed record StationProfileChoice(string Id, string Name);
}
