using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.Desktop;

internal sealed class StationProfilesWindow : Window
{
    private readonly IAgentApiClient _agent;
    private readonly string? _leaseToken;
    private readonly ComboBox _profile;
    private readonly TextBox _name;
    private readonly ComboBox _radioModel;
    private readonly TextBlock _details;
    private readonly TextBlock _activeState;
    private readonly TextBlock _status;
    private readonly Button _add;
    private readonly Button _delete;
    private readonly Button _makeActive;
    private readonly Button _save;
    private readonly List<RadioModelChoice> _radioModels =
    [
        new("icom-ic7100", "Icom IC-7100"),
        new("xiegu-x6100", "Xiegu X6100")
    ];
    private readonly List<StationDraft> _profiles = [];
    private string? _selectedId;
    private string? _activeId;
    private bool _fixedVirtualStation;
    private readonly bool _trainingStation;
    private bool _changing;

    public StationProfilesWindow(IAgentApiClient agent, string? leaseToken, bool trainingStation = false)
    {
        _agent = agent ?? throw new ArgumentNullException(nameof(agent));
        _leaseToken = leaseToken;
        _trainingStation = trainingStation;
        if (trainingStation)
        {
            _radioModels.Clear();
            _radioModels.Add(new("training-radio", UiText.Format("TrainingRadioModel", "Icom IC-7100")));
            _radioModels.Add(new("xiegu-x6100", UiText.Format("TrainingRadioModel", "Xiegu X6100")));
        }
        Title = UiText.Get("StationsWindowTitle");
        Width = 640;
        Height = 610;
        MinWidth = 600;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = new SolidColorBrush(Color.FromRgb(11, 16, 22));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");

        _profile = new ComboBox
        {
            Padding = new Thickness(9, 7, 9, 7),
            DisplayMemberPath = nameof(ProfileChoice.Name),
            Background = Brushes.White,
            Foreground = new SolidColorBrush(Color.FromRgb(23, 33, 43)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(52, 70, 86))
        };
        _profile.SelectionChanged += OnProfileChanged;
        _name = CreateTextBox();
        _radioModel = new ComboBox
        {
            Padding = new Thickness(9, 7, 9, 7),
            DisplayMemberPath = nameof(RadioModelChoice.Name),
            Background = Brushes.White,
            Foreground = new SolidColorBrush(Color.FromRgb(23, 33, 43)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(52, 70, 86)),
            ItemsSource = _radioModels
        };
        _radioModel.SelectionChanged += (_, _) => UpdateDetails();
        _details = CreateMutedText();
        _activeState = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(69, 214, 160)),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        _status = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(229, 181, 103)),
            Margin = new Thickness(0, 14, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };

        _add = CreateSecondaryButton(UiText.Get("Add"));
        _add.Click += OnAddClick;
        _delete = CreateSecondaryButton(UiText.Get("Delete"));
        _delete.Margin = new Thickness(8, 0, 0, 0);
        _delete.Click += OnDeleteClick;
        _makeActive = CreateSecondaryButton(UiText.Get("MakeActive"));
        _makeActive.Margin = new Thickness(0, 12, 0, 0);
        _makeActive.Click += OnMakeActiveClick;
        _save = new Button
        {
            Content = UiText.Get("Save"),
            Padding = new Thickness(18, 10, 18, 10),
            Background = new SolidColorBrush(Color.FromRgb(21, 154, 112)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            IsDefault = true
        };
        _save.Click += OnSaveClick;
        Button cancel = CreateSecondaryButton(UiText.Get("Cancel"));
        cancel.Margin = new Thickness(10, 0, 0, 0);
        cancel.IsCancel = true;

        StackPanel content = new() { Margin = new Thickness(24) };
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("StationProfiles"),
            FontSize = 24,
            FontWeight = FontWeights.SemiBold
        });
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("StationProfileExplanation"),
            Foreground = new SolidColorBrush(Color.FromRgb(145, 163, 181)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 5, 0, 15)
        });
        Grid profileRow = new();
        profileRow.ColumnDefinitions.Add(new ColumnDefinition());
        profileRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        profileRow.Children.Add(_profile);
        StackPanel profileActions = new()
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(8, 0, 0, 0)
        };
        Grid.SetColumn(profileActions, 1);
        profileActions.Children.Add(_add);
        profileActions.Children.Add(_delete);
        profileRow.Children.Add(profileActions);
        content.Children.Add(profileRow);
        content.Children.Add(CreateLabel(UiText.Get("StationName"), new Thickness(0, 14, 0, 4)));
        content.Children.Add(_name);
        content.Children.Add(CreateLabel(UiText.Get("RadioModel"), new Thickness(0, 14, 0, 4)));
        content.Children.Add(_radioModel);
        content.Children.Add(_details);
        content.Children.Add(_makeActive);
        content.Children.Add(_activeState);
        content.Children.Add(new TextBlock
        {
            Text = UiText.Get("StationSwitchExplanation"),
            Foreground = new SolidColorBrush(Color.FromRgb(145, 163, 181)),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 16, 0, 0)
        });
        content.Children.Add(_status);
        StackPanel actions = new()
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 20, 0, 0)
        };
        actions.Children.Add(_save);
        actions.Children.Add(cancel);
        content.Children.Add(actions);
        Content = content;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        UiLocalizer.Attach(this);
    }

    private void OnSourceInitialized(object? sender, EventArgs eventArgs)
    {
        const double offset = 42;
        double desiredLeft = Owner is null ? SystemParameters.WorkArea.Left + 80 : Owner.Left + offset;
        double desiredTop = Owner is null ? SystemParameters.WorkArea.Top + 80 : Owner.Top + offset;
        Left = Math.Clamp(
            desiredLeft,
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - Width);
        Top = Math.Clamp(
            desiredTop,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height);
    }

    private async void OnLoaded(object sender, RoutedEventArgs eventArgs)
    {
        try
        {
            Apply(await _agent.GetStationProfilesAsync().ConfigureAwait(true));
            if (string.IsNullOrWhiteSpace(_leaseToken))
            {
                _status.Text = UiText.Get("StationProfilesRequireControl");
                _save.IsEnabled = false;
                _add.IsEnabled = false;
                _delete.IsEnabled = false;
                _makeActive.IsEnabled = false;
                _name.IsReadOnly = true;
                _radioModel.IsEnabled = false;
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or
            InvalidDataException or InvalidOperationException)
        {
            _status.Text = UiText.DescribeFailure(exception);
            _save.IsEnabled = false;
        }
    }

    private void Apply(AgentStationProfilesResponse response)
    {
        _profiles.Clear();
        _profiles.AddRange(response.Profiles.Select(profile => new StationDraft(
            profile.Id,
            profile.Name,
            profile.RadioModelId,
            profile.RadioModelName,
            profile.Callsign,
            profile.HardwareConfigured)));
        AddAgentRadioModels(response.Profiles);
        _fixedVirtualStation = _trainingStation || response.Profiles.Count == 1 &&
            IsVirtualRadioModel(response.Profiles[0].RadioModelId);
        _activeId = response.ActiveProfileId;
        RefreshChoices(response.ActiveProfileId);
    }

    private void OnProfileChanged(object sender, SelectionChangedEventArgs eventArgs)
    {
        if (_changing || _profile.SelectedItem is not ProfileChoice choice)
        {
            return;
        }
        CaptureCurrent();
        RefreshChoices(choice.Id);
    }

    private void OnAddClick(object sender, RoutedEventArgs eventArgs)
    {
        if (_profiles.Count >= 32)
        {
            _status.Text = UiText.Get("StationProfilesMaximum");
            return;
        }
        CaptureCurrent();
        string id = $"station-{Guid.NewGuid():N}"[..20];
        string name = BuildUniqueName();
        _profiles.Add(new StationDraft(
            id,
            name,
            "icom-ic7100",
            "Icom IC-7100",
            null,
            false));
        RefreshChoices(id);
    }

    private void OnDeleteClick(object sender, RoutedEventArgs eventArgs)
    {
        if (_selectedId is null)
        {
            return;
        }
        if (_profiles.Count <= 1)
        {
            _status.Text = UiText.Get("StationProfileCannotDeleteOnly");
            return;
        }
        StationDraft selected = Find(_selectedId);
        if (MessageBox.Show(
                this,
                UiText.Format("StationProfileDeleteBody", selected.Name),
                UiText.Get("StationProfileDeleteTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }
        _profiles.Remove(selected);
        if (_activeId!.Equals(selected.Id, StringComparison.OrdinalIgnoreCase))
        {
            _activeId = _profiles[0].Id;
        }
        RefreshChoices(_profiles[0].Id);
    }

    private void OnMakeActiveClick(object sender, RoutedEventArgs eventArgs)
    {
        CaptureCurrent();
        if (_selectedId is not null)
        {
            _activeId = _selectedId;
            UpdateDetails();
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs eventArgs)
    {
        if (string.IsNullOrWhiteSpace(_leaseToken))
        {
            return;
        }
        _save.IsEnabled = false;
        _status.Text = string.Empty;
        try
        {
            CaptureCurrent();
            ValidateDrafts();
            ApplyAgentStationProfilesRequest request = new(
                _activeId!,
                _profiles.Select(profile => new AgentStationProfileDefinition(
                    profile.Id,
                    profile.Name,
                    profile.RadioModelId)).ToArray());
            await _agent.ApplyStationProfilesAsync(_leaseToken, request).ConfigureAwait(true);
            DialogResult = true;
        }
        catch (Exception exception) when (exception is HttpRequestException or
            InvalidDataException or InvalidOperationException or ArgumentException)
        {
            _status.Text = UiText.DescribeFailure(exception);
            _save.IsEnabled = true;
        }
    }

    private void RefreshChoices(string selectedId)
    {
        _changing = true;
        try
        {
            ProfileChoice[] choices = _profiles
                .Select(profile => new ProfileChoice(profile.Id, profile.Name))
                .ToArray();
            _profile.ItemsSource = choices;
            _profile.SelectedItem = choices.First(choice =>
                choice.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _changing = false;
        }
        ApplyDraft(selectedId);
    }

    private void ApplyDraft(string id)
    {
        StationDraft profile = Find(id);
        _selectedId = profile.Id;
        _name.Text = profile.Name;
        RadioModelChoice model = _radioModels.FirstOrDefault(choice =>
                choice.Id.Equals(profile.RadioModelId, StringComparison.OrdinalIgnoreCase)) ??
            AddRadioModel(profile.RadioModelId, profile.RadioModelName);
        _radioModel.SelectedItem = model;
        bool canEdit = !string.IsNullOrWhiteSpace(_leaseToken);
        _name.IsReadOnly = !canEdit;
        _radioModel.IsEnabled = canEdit && (_trainingStation || !_fixedVirtualStation);
        _add.IsEnabled = canEdit && !_fixedVirtualStation;
        _delete.IsEnabled = canEdit && !_fixedVirtualStation && _profiles.Count > 1;
        _makeActive.IsEnabled = canEdit && !_fixedVirtualStation &&
            (_activeId is null ||
             !_activeId.Equals(profile.Id, StringComparison.OrdinalIgnoreCase));
        UpdateDetails();
    }

    private void CaptureCurrent()
    {
        if (_changing || _selectedId is null)
        {
            return;
        }
        int index = _profiles.FindIndex(profile =>
            profile.Id.Equals(_selectedId, StringComparison.OrdinalIgnoreCase));
        if (index < 0 || _radioModel.SelectedItem is not RadioModelChoice model)
        {
            return;
        }
        _profiles[index] = _profiles[index] with
        {
            Name = _name.Text.Trim(),
            RadioModelId = model.Id,
            RadioModelName = model.Name
        };
    }

    private void UpdateDetails()
    {
        if (_selectedId is null)
        {
            return;
        }
        StationDraft selected = Find(_selectedId);
        string modelId = (_radioModel.SelectedItem as RadioModelChoice)?.Id ?? selected.RadioModelId;
        _details.Text = UiText.Format(
                "StationProfileDetails",
                selected.Callsign ?? UiText.Get("NotSet"),
                selected.HardwareConfigured
                    ? UiText.Get("Configured")
                    : UiText.Get("NotConfigured")) +
            (modelId == "xiegu-x6100"
                ? Environment.NewLine + UiText.Get("X6100CapabilitySummary")
                : string.Empty);
        _activeState.Text = _activeId is not null &&
            _activeId.Equals(selected.Id, StringComparison.OrdinalIgnoreCase)
                ? UiText.Get("StationWillBeActive")
                : UiText.Format("StationRemainsActive", Find(_activeId!).Name);
    }

    private void ValidateDrafts()
    {
        if (_profiles.Count == 0 || string.IsNullOrWhiteSpace(_activeId) ||
            !_profiles.Any(profile => profile.Id.Equals(_activeId, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidDataException(UiText.Get("SelectActiveStation"));
        }
        foreach (StationDraft profile in _profiles)
        {
            if (profile.Name.Length is < 1 or > 80 || profile.Name.Any(char.IsControl))
            {
                throw new InvalidDataException(UiText.Get("StationNameLength"));
            }
        }
        if (_profiles.Select(static profile => profile.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase).Count() != _profiles.Count)
        {
            throw new InvalidDataException(UiText.Get("StationNamesUnique"));
        }
    }

    private StationDraft Find(string id) => _profiles.First(profile =>
        profile.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    private string BuildUniqueName()
    {
        for (int number = 1; number <= 32; number++)
        {
            string candidate = number == 1
                ? UiText.Get("NewStation")
                : UiText.Format("NewStationNumber", number);
            if (_profiles.All(profile =>
                    !profile.Name.Equals(candidate, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }
        return UiText.Format("StationNumber", _profiles.Count + 1);
    }

    private void AddAgentRadioModels(
        IEnumerable<AgentStationProfileSummary> profiles)
    {
        foreach (AgentStationProfileSummary profile in profiles)
        {
            if (_radioModels.Any(model =>
                    model.Id.Equals(
                        profile.RadioModelId,
                        StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            AddRadioModel(profile.RadioModelId, profile.RadioModelName);
        }
    }

    private RadioModelChoice AddRadioModel(string id, string? name)
    {
        RadioModelChoice model = new(
            id,
            string.IsNullOrWhiteSpace(name) ? id : name);
        _radioModels.Add(model);
        _radioModel.Items.Refresh();
        return model;
    }

    private static bool IsVirtualRadioModel(string id) =>
        id.Equals("simulator", StringComparison.OrdinalIgnoreCase) ||
        id.Equals("virtual-cw", StringComparison.OrdinalIgnoreCase);

    private static TextBox CreateTextBox() => new()
    {
        Padding = new Thickness(9, 7, 9, 7),
        Background = new SolidColorBrush(Color.FromRgb(14, 21, 29)),
        Foreground = Brushes.White,
        BorderBrush = new SolidColorBrush(Color.FromRgb(52, 70, 86))
    };

    private static TextBlock CreateMutedText() => new()
    {
        Foreground = new SolidColorBrush(Color.FromRgb(145, 163, 181)),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 10, 0, 0)
    };

    private static TextBlock CreateLabel(string text, Thickness margin) => new()
    {
        Text = text,
        Foreground = new SolidColorBrush(Color.FromRgb(145, 163, 181)),
        Margin = margin
    };

    private static Button CreateSecondaryButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(12, 7, 12, 7),
        Background = new SolidColorBrush(Color.FromRgb(39, 55, 70)),
        Foreground = Brushes.White,
        BorderThickness = new Thickness(0)
    };

    private sealed record ProfileChoice(string Id, string Name);
    private sealed record RadioModelChoice(string Id, string Name);
    private sealed record StationDraft(
        string Id,
        string Name,
        string RadioModelId,
        string RadioModelName,
        string? Callsign,
        bool HardwareConfigured);
}
