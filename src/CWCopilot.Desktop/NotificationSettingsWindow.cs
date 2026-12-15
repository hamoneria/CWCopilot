using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CWCopilot.Desktop.Localization;
using CWCopilot.Runtime.Notifications;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Notifications;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

internal sealed class NotificationSettingsWindow : Window, IDisposable
{
    private readonly NotificationSettingsStore _store;
    private readonly WindowsCredentialManagerStore _secrets;
    private readonly ObservableCollection<NotificationDestinationSettings> _destinations = [];
    private readonly ListBox _list = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _transport = new();
    private readonly TextBox _target = new();
    private readonly TextBox _topic = new();
    private readonly TextBox _endpoint = new();
    private readonly PasswordBox _credential = new();
    private readonly TextBox _minimumIntervalSeconds = new() { Text = "3" };
    private readonly TextBox _smtpUser = new();
    private readonly TextBox _smtpPort = new() { Text = "587" };
    private readonly CheckBox _smtpTls = new() { Content = "SMTP TLS", IsChecked = true };
    private readonly TextBox _digestIntervalMinutes = new() { Text = "15" };
    private readonly CheckBox _enabled = new() { Content = UiText.Get("Enabled"), IsChecked = true };
    private readonly CheckBox _raw = new() { Content = UiText.Get("NotifyDecodedFragments") };
    private readonly CheckBox _received = new() { Content = UiText.Get("NotifyReceivedMessages") };
    private readonly CheckBox _cq = new() { Content = UiText.Get("NotifyCq") };
    private readonly CheckBox _ownCall = new() { Content = UiText.Get("NotifyOwnCallsign"), IsChecked = true };
    private readonly CheckBox _tx = new() { Content = UiText.Get("NotifyEveryTransmission") };
    private readonly CheckBox _qsoStarted = new() { Content = UiText.Get("NotifyQsoStarted") };
    private readonly CheckBox _qsoCompleted = new() { Content = UiText.Get("NotifyQsoCompleted"), IsChecked = true };
    private readonly CheckBox _qsoTranscript = new() { Content = UiText.Get("NotifyQsoTranscript") };
    private readonly CheckBox _digest = new() { Content = UiText.Get("NotifyDigest") };
    private readonly CheckBox _errors = new() { Content = UiText.Get("NotifyFailures"), IsChecked = true };
    private readonly TextBlock _status = new() { Foreground = Brushes.Orange };
    private readonly Dictionary<string, string> _pendingSecrets = new(StringComparer.Ordinal);
    private readonly HashSet<string> _deletedCredentialIds = new(StringComparer.Ordinal);
    private NotificationSettings _loaded = new();
    private string? _editingId;
    private bool _disposed;

    public NotificationSettingsWindow() : this(AppContext.BaseDirectory)
    {
    }

    internal NotificationSettingsWindow(string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        Title = UiText.Get("NotificationsWindowTitle");
        Width = 900;
        Height = 720;
        MinWidth = 760;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(11, 16, 22));
        Foreground = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        CWCopilotDataPaths paths = DesktopInstanceContext.ResolveDataPaths(baseDirectory);
        _store = new NotificationSettingsStore(
            Path.Combine(paths.UserSettingsDirectory, "notifications.json"));
        _secrets = new WindowsCredentialManagerStore(
            DesktopInstanceContext.CredentialPrefix("Notifications"));
        _list.ItemsSource = _destinations;
        _list.DisplayMemberPath = nameof(NotificationDestinationSettings.Name);
        _list.SelectionChanged += (_, _) => LoadSelected();
        foreach (NotificationTransportKind kind in Enum.GetValues<NotificationTransportKind>())
        {
            _transport.Items.Add(kind);
        }
        _transport.SelectedItem = NotificationTransportKind.Telegram;
        Content = BuildLayout();
        Loaded += OnLoaded;
        Closed += (_, _) => Dispose();
        UiLocalizer.Attach(this);
    }

    private Grid BuildLayout()
    {
        Grid root = new() { Margin = new Thickness(20) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        StackPanel left = new();
        left.Children.Add(Heading(UiText.Get("Destinations")));
        left.Children.Add(new TextBlock
        {
            Text = UiText.Get("DestinationExplanation"),
            Foreground = Muted(),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 10)
        });
        _list.MinHeight = 400;
        left.Children.Add(_list);
        WrapPanel listActions = new() { Margin = new Thickness(0, 8, 0, 0) };
        listActions.Children.Add(Button(UiText.Get("Add"), NewDestination));
        listActions.Children.Add(Button(UiText.Get("Delete"), DeleteSelected, danger: true));
        left.Children.Add(listActions);
        root.Children.Add(left);

        ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        StackPanel form = new() { Margin = new Thickness(22, 0, 0, 0) };
        form.Children.Add(Heading(UiText.Get("DestinationSettings")));
        form.Children.Add(_enabled);
        form.Children.Add(Field(UiText.Get("NameLabel"), _name));
        form.Children.Add(Field(UiText.Get("Transport"), _transport));
        form.Children.Add(Field(
            UiText.Get("NotificationTarget"),
            _target));
        form.Children.Add(Field(UiText.Get("NotificationTopic"), _topic));
        form.Children.Add(Field(
            UiText.Get("NotificationEndpoint"),
            _endpoint));
        form.Children.Add(Field(
            UiText.Get("NotificationCredential"),
            _credential));
        form.Children.Add(Field(
            UiText.Get("NotificationMinimumInterval"),
            _minimumIntervalSeconds));
        form.Children.Add(Field(UiText.Get("SmtpUser"), _smtpUser));
        form.Children.Add(Field(UiText.Get("SmtpPort"), _smtpPort));
        form.Children.Add(_smtpTls);
        form.Children.Add(new TextBlock
        {
            Text = UiText.Get("NotificationCredentialHint"),
            Foreground = Muted(),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 12)
        });
        form.Children.Add(Heading(UiText.Get("NotificationEvents")));
        foreach (CheckBox checkBox in new[]
        {
            _raw, _received, _cq, _ownCall, _tx, _qsoStarted, _qsoCompleted,
            _qsoTranscript, _errors, _digest
        })
        {
            checkBox.Margin = new Thickness(0, 4, 0, 0);
            form.Children.Add(checkBox);
        }
        form.Children.Add(Field(
            UiText.Get("DigestInterval"),
            _digestIntervalMinutes));
        WrapPanel formActions = new() { Margin = new Thickness(0, 16, 0, 0) };
        formActions.Children.Add(Button(UiText.Get("ApplyToList"), ApplyDraft));
        formActions.Children.Add(Button(UiText.Get("SyntheticNotificationTest"), TestAsync));
        form.Children.Add(formActions);
        form.Children.Add(_status);
        scroll.Content = form;
        Grid.SetColumn(scroll, 1);
        root.Children.Add(scroll);

        DockPanel bottom = new() { Margin = new Thickness(0, 16, 0, 0) };
        Button cancel = Button(UiText.Get("Cancel"), () =>
        {
            DialogResult = false;
            return Task.CompletedTask;
        });
        Button save = Button(UiText.Get("Save"), SaveAsync);
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(save, Dock.Right);
        bottom.Children.Add(cancel);
        bottom.Children.Add(save);
        Grid.SetRow(bottom, 1);
        Grid.SetColumnSpan(bottom, 2);
        root.Children.Add(bottom);
        return root;
    }

    private async void OnLoaded(object sender, RoutedEventArgs eventArgs)
    {
        _loaded = await _store.LoadAsync().ConfigureAwait(true);
        _digestIntervalMinutes.Text = _loaded.DigestIntervalMinutes.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        foreach (NotificationDestinationSettings destination in _loaded.EffectiveDestinations)
        {
            _destinations.Add(destination);
        }
        if (_destinations.Count == 0)
        {
            await NewDestination().ConfigureAwait(true);
        }
        else
        {
            _list.SelectedIndex = 0;
        }
    }

    private Task NewDestination()
    {
        _editingId = null;
        _list.SelectedItem = null;
        _name.Text = UiText.Format("NotificationDestinationDefaultName", _destinations.Count + 1);
        _transport.SelectedItem = NotificationTransportKind.Telegram;
        _target.Text = string.Empty;
        _topic.Text = string.Empty;
        _endpoint.Text = string.Empty;
        _credential.Clear();
        _minimumIntervalSeconds.Text = "3";
        _smtpUser.Text = string.Empty;
        _smtpPort.Text = "587";
        _smtpTls.IsChecked = true;
        _enabled.IsChecked = true;
        ApplyEventFlags(DefaultEvents());
        return Task.CompletedTask;
    }

    private Task ApplyDraft()
    {
        NotificationDestinationSettings draft = CreateDraft();
        int existing = _destinations
            .Select((item, index) => (item, index))
            .Where(pair => pair.item.Id.Equals(draft.Id, StringComparison.OrdinalIgnoreCase))
            .Select(static pair => pair.index)
            .DefaultIfEmpty(-1)
            .First();
        if (existing >= 0)
        {
            _destinations[existing] = draft;
            _list.SelectedIndex = existing;
        }
        else
        {
            _destinations.Add(draft);
            _list.SelectedItem = draft;
        }
        _editingId = draft.Id;
        if (!string.IsNullOrWhiteSpace(_credential.Password) && draft.CredentialId is not null)
        {
            _pendingSecrets[draft.CredentialId] = _credential.Password;
            _credential.Clear();
        }
        _status.Text = UiText.Get("NotificationDraftChanged");
        return Task.CompletedTask;
    }

    private Task DeleteSelected()
    {
        if (_list.SelectedItem is NotificationDestinationSettings selected)
        {
            _destinations.Remove(selected);
            if (!string.IsNullOrWhiteSpace(selected.CredentialId))
            {
                _deletedCredentialIds.Add(selected.CredentialId);
                _pendingSecrets.Remove(selected.CredentialId);
            }
            _editingId = null;
        }
        return Task.CompletedTask;
    }

    private async Task TestAsync()
    {
        NotificationDestinationSettings draft = CreateDraft();
        Dictionary<string, string> overlay = new(StringComparer.Ordinal);
        string? secret = _credential.Password;
        if (!string.IsNullOrWhiteSpace(secret) && draft.CredentialId is not null)
        {
            overlay[draft.CredentialId] = secret;
        }
        else if (draft.CredentialId is not null &&
            _pendingSecrets.TryGetValue(draft.CredentialId, out string? pending))
        {
            overlay[draft.CredentialId] = pending;
        }
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(15) };
        NotificationDispatcher dispatcher = new(http, new OverlaySecretStore(_secrets, overlay));
        IReadOnlyList<NotificationDeliveryResult> result =
            await dispatcher.SendSyntheticTestAsync(
                    new NotificationSettings(Destinations: [draft], DuplicateWindowSeconds: 0))
                .ConfigureAwait(true);
        NotificationDeliveryResult? item = result.Count > 0 ? result[0] : null;
        _status.Text = item?.Delivered == true
            ? UiText.Get("NotificationTestDelivered")
            : UiText.Format(
                "NotificationTestFailed",
                UiText.Get(item is null ? "NotificationNoActiveDestination" : "NotificationCheckSettings"));
    }

    private async Task SaveAsync()
    {
        await ApplyDraft().ConfigureAwait(true);
        int digestIntervalMinutes = ParseInteger(
            _digestIntervalMinutes.Text,
            1,
            1440,
            UiText.Get("DigestIntervalLabel"));
        NotificationSettings settings = _loaded with
        {
            Destinations = _destinations.ToArray(),
            DigestIntervalMinutes = digestIntervalMinutes
        };
        await _store.SaveAsync(settings).ConfigureAwait(true);
        foreach ((string credentialId, string secret) in _pendingSecrets)
        {
            _secrets.Save(credentialId, secret);
        }
        foreach (string credentialId in _deletedCredentialIds)
        {
            _secrets.Delete(credentialId);
        }
        _pendingSecrets.Clear();
        _deletedCredentialIds.Clear();
        DialogResult = true;
    }

    private NotificationDestinationSettings CreateDraft()
    {
        string name = _name.Text.Trim();
        string target = _target.Text.Trim();
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(target))
        {
            throw new InvalidOperationException(
                UiText.Get("NotificationNameAndTargetRequired"));
        }
        string id = _editingId ?? $"destination-{Guid.NewGuid():N}"[..24];
        NotificationTransportKind transport =
            (NotificationTransportKind)(_transport.SelectedItem ??
                NotificationTransportKind.Telegram);
        int minimumIntervalSeconds = ParseInteger(
            _minimumIntervalSeconds.Text,
            0,
            3600,
            UiText.Get("MinimumIntervalLabel"));
        int smtpPort = ParseInteger(_smtpPort.Text, 1, 65535, UiText.Get("SmtpPort"));
        return new NotificationDestinationSettings(
            id,
            name,
            transport,
            _enabled.IsChecked == true,
            target,
            Empty(_topic.Text),
            $"notification-{id}",
            ReadEventFlags(),
            minimumIntervalSeconds,
            Endpoint: Empty(_endpoint.Text),
            SmtpUser: Empty(_smtpUser.Text),
            SmtpPort: smtpPort,
            SmtpUseTls: _smtpTls.IsChecked == true);
    }

    private void LoadSelected()
    {
        if (_list.SelectedItem is not NotificationDestinationSettings item)
        {
            return;
        }
        _editingId = item.Id;
        _name.Text = item.Name;
        _transport.SelectedItem = item.Transport;
        _target.Text = item.Target;
        _topic.Text = item.Topic ?? string.Empty;
        _endpoint.Text = item.Endpoint ?? string.Empty;
        _credential.Clear();
        _minimumIntervalSeconds.Text = item.MinimumIntervalSeconds.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        _smtpUser.Text = item.SmtpUser ?? string.Empty;
        _smtpPort.Text = item.SmtpPort.ToString(
            System.Globalization.CultureInfo.InvariantCulture);
        _smtpTls.IsChecked = item.SmtpUseTls;
        _enabled.IsChecked = item.Enabled;
        ApplyEventFlags(item.Events);
    }

    private NotificationEventKinds ReadEventFlags()
    {
        NotificationEventKinds value = NotificationEventKinds.None;
        if (_raw.IsChecked == true) value |= NotificationEventKinds.DecodedFragment;
        if (_received.IsChecked == true) value |= NotificationEventKinds.ReceivedMessage;
        if (_cq.IsChecked == true) value |= NotificationEventKinds.CqDetected;
        if (_ownCall.IsChecked == true) value |= NotificationEventKinds.OwnCallsignDetected;
        if (_tx.IsChecked == true) value |= NotificationEventKinds.Transmission;
        if (_qsoStarted.IsChecked == true) value |= NotificationEventKinds.QsoStarted;
        if (_qsoCompleted.IsChecked == true) value |= NotificationEventKinds.QsoCompleted;
        if (_qsoTranscript.IsChecked == true) value |= NotificationEventKinds.QsoTranscript;
        if (_errors.IsChecked == true)
        {
            value |= NotificationEventKinds.Warning |
                NotificationEventKinds.EmergencyStop |
                NotificationEventKinds.AgentDisconnected |
                NotificationEventKinds.RadioDisconnected |
                NotificationEventKinds.AudioDisconnected;
        }
        if (_digest.IsChecked == true) value |= NotificationEventKinds.Digest;
        return value;
    }

    private void ApplyEventFlags(NotificationEventKinds value)
    {
        _raw.IsChecked = value.HasFlag(NotificationEventKinds.DecodedFragment);
        _received.IsChecked = value.HasFlag(NotificationEventKinds.ReceivedMessage);
        _cq.IsChecked = value.HasFlag(NotificationEventKinds.CqDetected);
        _ownCall.IsChecked = value.HasFlag(NotificationEventKinds.OwnCallsignDetected);
        _tx.IsChecked = value.HasFlag(NotificationEventKinds.Transmission);
        _qsoStarted.IsChecked = value.HasFlag(NotificationEventKinds.QsoStarted);
        _qsoCompleted.IsChecked = value.HasFlag(NotificationEventKinds.QsoCompleted);
        _qsoTranscript.IsChecked = value.HasFlag(NotificationEventKinds.QsoTranscript);
        _errors.IsChecked = value.HasFlag(NotificationEventKinds.Warning) ||
            value.HasFlag(NotificationEventKinds.EmergencyStop);
        _digest.IsChecked = value.HasFlag(NotificationEventKinds.Digest);
    }

    private static NotificationEventKinds DefaultEvents() =>
        NotificationEventKinds.OwnCallsignDetected |
        NotificationEventKinds.QsoCompleted |
        NotificationEventKinds.Warning |
        NotificationEventKinds.EmergencyStop |
        NotificationEventKinds.AgentDisconnected |
        NotificationEventKinds.RadioDisconnected |
        NotificationEventKinds.AudioDisconnected;

    private static StackPanel Field(string label, Control control)
    {
        StackPanel panel = new() { Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(new TextBlock { Text = label, Foreground = Muted() });
        control.Margin = new Thickness(0, 4, 0, 0);
        panel.Children.Add(control);
        return panel;
    }

    private static TextBlock Heading(string text) => new()
    {
        Text = text,
        FontSize = 18,
        FontWeight = FontWeights.SemiBold
    };

    private static SolidColorBrush Muted() =>
        new(Color.FromRgb(145, 163, 181));

    private static Button Button(string text, Func<Task> action, bool danger = false)
    {
        Button button = new()
        {
            Content = text,
            Margin = new Thickness(0, 0, 8, 0),
            Padding = new Thickness(14, 8, 14, 8),
            Background = new SolidColorBrush(
                danger ? Color.FromRgb(216, 75, 85) : Color.FromRgb(21, 154, 112)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0)
        };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try
            {
                await action().ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is InvalidDataException or
                InvalidOperationException or HttpRequestException or
                OperationCanceledException)
            {
                MessageBox.Show(
                    UiText.DescribeFailure(exception),
                    UiText.Get("NotificationsButton"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            finally
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    private static string? Empty(string value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int ParseInteger(string text, int minimum, int maximum, string label)
    {
        if (!int.TryParse(
                text,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out int value) ||
            value < minimum ||
            value > maximum)
        {
            throw new InvalidOperationException(
                UiText.Format(
                    "IntegerRangeRequired",
                    UiLocalizer.Translate(label),
                    minimum,
                    maximum));
        }
        return value;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _store.Dispose();
        GC.SuppressFinalize(this);
    }

    private sealed class OverlaySecretStore(
        ISecretStore fallback,
        IReadOnlyDictionary<string, string> overlay) : ISecretStore
    {
        public string? Read(string credentialId) =>
            overlay.TryGetValue(credentialId, out string? value)
                ? value
                : fallback.Read(credentialId);

        public void Save(string credentialId, string secret) =>
            throw new NotSupportedException();

        public void Delete(string credentialId) =>
            throw new NotSupportedException();

        public bool Exists(string credentialId) =>
            overlay.ContainsKey(credentialId) || fallback.Exists(credentialId);
    }
}
