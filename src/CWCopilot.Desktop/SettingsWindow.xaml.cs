using System.IO;
using System.Windows;
using System.Windows.Controls;
using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.Desktop;

public partial class SettingsWindow : Window, IDisposable
{
    private readonly SettingsWindowViewModel _viewModel;
    private readonly IAgentApiClient _updateStation;
    private readonly DesktopLanguageSettingsStore _languageStore;
    private readonly bool _focusCwStyle;
    private readonly bool _focusHardware;
    private string _loadedLanguage = "system";
    private bool _disposed;
    private bool _saving;

    public bool NotificationSettingsChanged { get; private set; }
    public bool LanguageChanged { get; private set; }
    public LaunchProfile? RequestedLaunchProfile { get; private set; }

    public SettingsWindow(
        IAgentApiClient agent,
        Action<string>? diagnosticLog = null,
        string? existingLeaseToken = null,
        DesktopCwStylePreferencesStore? cwStylePreferencesStore = null,
        DesktopOperatingPreferencesStore? operatingPreferencesStore = null,
        bool focusCwStyle = false,
        bool focusHardware = false,
        bool readOnlyStation = false)
        : this(
            agent,
            diagnosticLog,
            existingLeaseToken,
            cwStylePreferencesStore,
            focusCwStyle,
            languageStore: null,
            aiSettingsStore: null,
            aiCredentialStore: null,
            aiConnectionTester: null,
            operatingPreferencesStore: operatingPreferencesStore,
            readOnlyStation: readOnlyStation)
    {
        _focusHardware = focusHardware;
    }

    internal SettingsWindow(
        IAgentApiClient agent,
        Action<string>? diagnosticLog,
        string? existingLeaseToken,
        DesktopCwStylePreferencesStore? cwStylePreferencesStore,
        bool focusCwStyle,
        DesktopLanguageSettingsStore? languageStore,
        AiProviderSettingsStore? aiSettingsStore,
        IAiCredentialStore? aiCredentialStore,
        AiProviderConnectionTester? aiConnectionTester,
        DesktopOperatingPreferencesStore? operatingPreferencesStore = null,
        bool readOnlyStation = false)
    {
        _focusCwStyle = focusCwStyle;
        _updateStation = agent;
        _viewModel = new SettingsWindowViewModel(
            agent,
            diagnosticLog,
            aiSettingsStore,
            aiCredentialStore,
            aiConnectionTester,
            cwStylePreferencesStore: cwStylePreferencesStore,
            operatingPreferencesStore: operatingPreferencesStore,
            existingLeaseToken: existingLeaseToken,
            readOnlyStation: readOnlyStation);
        CWCopilotDataPaths dataPaths =
            DesktopInstanceContext.ResolveDataPaths(AppContext.BaseDirectory);
        _languageStore = languageStore ?? new DesktopLanguageSettingsStore(
            Path.Combine(dataPaths.UserSettingsDirectory, "language.json"));
        InitializeComponent();
        UpdatesButton.Content = Updates.UpdatesWindow.ButtonLabel;
        DataContext = _viewModel;
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;
        UiLocalizer.Attach(this);
    }

    private void OnUpdatesClick(object sender, RoutedEventArgs eventArgs)
    {
        using Updates.UpdatesWindow updates = new(_updateStation) { Owner = this };
        updates.ShowDialog();
    }

    private void OnSourceInitialized(object? sender, EventArgs eventArgs)
    {
        const double offset = 36;
        Rect workArea = DesktopWindowWorkArea.Get(Owner ?? this);
        MinWidth = Math.Min(MinWidth, workArea.Width);
        MinHeight = Math.Min(MinHeight, workArea.Height);
        Width = Math.Min(Width, workArea.Width);
        Height = Math.Min(Height, workArea.Height);
        double width = Width;
        double height = Height;
        double desktopLeft = workArea.Left;
        double desktopTop = workArea.Top;
        double desktopRight = workArea.Right;
        double desktopBottom = workArea.Bottom;
        double desiredLeft = Owner is null
            ? desktopLeft + ((workArea.Width - width) / 2)
            : Owner.Left + offset;
        double desiredTop = Owner is null
            ? desktopTop + ((workArea.Height - height) / 2)
            : Owner.Top + offset;
        Left = Math.Clamp(desiredLeft, desktopLeft, Math.Max(desktopLeft, desktopRight - width));
        Top = Math.Clamp(desiredTop, desktopTop, Math.Max(desktopTop, desktopBottom - height));
    }

    private async void OnLoaded(object sender, RoutedEventArgs eventArgs)
    {
        UiLocalizer.Apply(this);
        DesktopLanguageSettings language = await _languageStore.LoadAsync().ConfigureAwait(true);
        _loadedLanguage = language.Language;
        IReadOnlyList<DesktopLanguageOption> languages =
            DesktopLanguageCatalog.GetAvailable();
        LanguageComboBox.ItemsSource = languages;
        LanguageComboBox.SelectedValue = language.Language;
        if (LanguageComboBox.SelectedItem is null)
        {
            LanguageComboBox.SelectedValue = "en";
        }
        await _viewModel.LoadAsync().ConfigureAwait(true);
        if (_disposed) return;
        UiLocalizer.Apply(this);
        if (_focusHardware)
        {
            HardwareSettingsTab.IsSelected = true;
            HardwareSettingsCard.BringIntoView();
        }
        else if (_focusCwStyle)
        {
            CwSettingsTab.IsSelected = true;
            CwStyleSettingsCard.BringIntoView();
        }
    }

    private void OnClosed(object? sender, EventArgs eventArgs) => Dispose();

    private void OnAiProviderSelectionChanged(object sender, SelectionChangedEventArgs eventArgs) => AiApiKeyBox?.Clear();

    private void OnAiApiKeyChanged(object sender, RoutedEventArgs eventArgs)
    {
        if (sender is PasswordBox passwordBox)
        {
            _viewModel.SetPendingAiApiKey(passwordBox.Password);
        }
    }

    private async void OnSaveClick(object sender, RoutedEventArgs eventArgs)
    {
        if (_saving || _viewModel.IsBusy)
        {
            return;
        }

        _saving = true;
        SaveStatusPanel.Background = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromRgb(30, 44, 57));
        try
        {
            if (!await _viewModel.SaveAllAsync().ConfigureAwait(true))
            {
                ShowSaveError(_viewModel.StatusMessage);
                return;
            }
            if (_disposed) return;
            string language = LanguageComboBox.SelectedValue as string ?? "system";
            await _languageStore.SaveAsync(new DesktopLanguageSettings(language))
                .ConfigureAwait(true);
            LanguageChanged = RequiresLanguageRestart(_loadedLanguage, language);
            DialogResult = true;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            ShowSaveError(UiText.DescribeFailure(exception));
        }
        finally
        {
            _saving = false;
        }
    }

    private void ShowSaveError(string message)
    {
        if (!_disposed)
        {
            SaveStatusPanel.Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromRgb(64, 29, 42));
            if (string.Equals(message, UiText.Get("OperatorCallsignRequired"), StringComparison.Ordinal))
            {
                OperatorSettingsTab.IsSelected = true;
                OperatorCallsignBox.Focus();
            }
            MessageBox.Show(this, message, UiText.Get("SettingsSaveFailed"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal static bool RequiresLanguageRestart(
        string loadedLanguage,
        string selectedLanguage) =>
        !string.Equals(
            loadedLanguage,
            selectedLanguage,
            StringComparison.OrdinalIgnoreCase);

    private async void OnDeleteAiKeyClick(object sender, RoutedEventArgs eventArgs)
    {
        if (_viewModel.IsBusy || MessageBox.Show(
                this,
                UiText.Get("DeleteApiKeyBody"),
                UiText.Get("DeleteApiKeyTitle"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
        {
            return;
        }

        await _viewModel.DeleteAiKeyAsync().ConfigureAwait(true);
    }

    private void OnConnectionSettingsClick(object sender, RoutedEventArgs eventArgs)
    {
        if (ProductLaunchContext.Enabled)
        {
            LaunchProfilesWindow profiles = new(ProductLaunchContext.Store, ProductLaunchContext.Profile?.Id)
            {
                Owner = this
            };
            if (profiles.ShowDialog() == true)
            {
                RequestedLaunchProfile = profiles.SelectedProfile;
                DialogResult = false;
            }
            return;
        }
        ConnectionSettingsWindow window = new(AppContext.BaseDirectory)
        {
            Owner = this
        };
        if (window.ShowDialog() == true)
        {
            MessageBox.Show(
                this,
                UiText.Get("ConnectionSavedRestart"),
                UiText.Get("ConnectionWindowTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
    }

    private void OnNotificationSettingsClick(object sender, RoutedEventArgs eventArgs)
    {
        if (new NotificationSettingsWindow { Owner = this }.ShowDialog() == true)
        {
            NotificationSettingsChanged = true;
        }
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
