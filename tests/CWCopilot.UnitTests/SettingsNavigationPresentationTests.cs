using System.Dynamic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CWCopilot.Agent;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class SettingsNavigationPresentationTests
{
    private static readonly string[] SyntheticPorts = ["SYNTHETIC-CAT"];

    [Theory]
    [InlineData(120, "ru", true)]
    [InlineData(144, "de", false)]
    [InlineData(192, "en", true)]
    public async Task BackupPreviewKeepsBothActionsVisibleAtHighDpi(int dpi, string language, bool importing)
    {
        string directory = Directory.CreateTempSubdirectory("cw-backup-layout-").FullName;
        try
        {
            LaunchProfile profile = new() { Name = "Synthetic training", Training = true, HostsTrainingRoom = true };
            ProfileBackupArchive archive = await new ProfileBackupService(directory, StationSessionStore.ValidateAutomation)
                .CaptureAsync(profile);
            RunSta(() =>
            {
                UiText.ApplyLanguage(language);
                LaunchProfilesWindow picker = new(new LaunchProfileStore(Path.Combine(directory, "settings")));
                Window preview = picker.CreateBackupPreview(archive, importing);
                try
                {
                    DpiScale scale = new(dpi / 96d, dpi / 96d);
                    VisualTreeHelper.SetRootDpi(picker, scale);
                    VisualTreeHelper.SetRootDpi(preview, scale);
                    FrameworkElement profileLayout = Arrange(picker, 640, 440);
                    Save(profileLayout, 640, 440, $"launch-profiles-{language}-{dpi}.png", dpi);
                    FrameworkElement layout = Arrange(preview, 420, 345);
                    Button ok = Assert.Single(FindChildren<Button>(layout), button => button.IsDefault);
                    Button cancel = Assert.Single(FindChildren<Button>(layout), button => button.IsCancel);
                    AssertWithin(ok, layout, 420, 345);
                    AssertWithin(cancel, layout, 420, 345);
                    Assert.Equal(UiText.Get(importing ? "ProfileBackupImportNew" : "ProfileBackupChooseFile"), ok.Content);
                    ScrollViewer body = Assert.Single(FindChildren<ScrollViewer>(layout));
                    Assert.True(body.ScrollableHeight > 0);
                    Assert.True(body.TranslatePoint(new Point(0, body.ActualHeight), layout).Y <=
                        ok.TranslatePoint(new Point(0, 0), layout).Y);
                    Save(layout, 420, 345, $"backup-preview-{language}-{dpi}.png", dpi);
                }
                finally { preview.Close(); picker.Close(); }
            });
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Theory]
    [InlineData(560, 560, 0, "ru", false)]
    [InlineData(560, 560, 2, "ru", false)]
    [InlineData(560, 560, 2, "de", false)]
    [InlineData(800, 720, 2, "ru", false)]
    [InlineData(650, 620, 4, "ru", false)]
    [InlineData(560, 560, 2, "ru", true)]
    public void SettingsSectionsKeepPrimaryActionsAndPowerLimitsVisible(int width, int height, int section, string language, bool partialSave)
    {
        RunSta(() =>
        {
            UiText.ApplyLanguage(language);
            string root = Path.Combine(Path.GetTempPath(), "cwcopilot-ui-settings-" + Guid.NewGuid().ToString("N"));
            using SettingsWindow window = new(new SimulatedAgentApiClient(), null, null, null, false,
                new DesktopLanguageSettingsStore(Path.Combine(root, "language.json")),
                new AiProviderSettingsStore(Path.Combine(root, "ai.json")), new EmptyCredentials(), null);
            SettingsWindowViewModel model = Assert.IsType<SettingsWindowViewModel>(window.DataContext);
            dynamic preview = ClonePublicProperties(model);
            preview.StationProfileSummary = "Станция: Учебная станция · Virtual CW";
            preview.Callsign = "XX0TEST"; preview.OperatorName = "Учебный оператор";
            preview.Qth = "Учебная станция"; preview.Country = "Учебная страна"; preview.City = "Учебный город";
            preview.HardwareSummary = "Учебный трансивер · Virtual CW";
            preview.AudioSummary = "Учебный аудиовход";
            preview.HardwareSelectionStatus = UiText.Get("HardwareSelectionPending");
            preview.HasHardwareDiscovery = true;
            preview.HardwareSerialPorts = SyntheticPorts;
            preview.SelectedHardwarePort = "SYNTHETIC-CAT";
            preview.HardwareAudioInputs = new[] { new AgentAudioInputOption("synthetic-audio", "Учебный аудиовход", true) };
            preview.SelectedHardwareAudioInputId = "synthetic-audio";
            preview.StatusMessage = UiText.Get("HardwareSelectionPending");
            if (partialSave) preview.StatusMessage = UiText.Format("SettingsPartiallySaved",
                string.Join(", ", UiText.Get("SettingsSavedHardware"), UiText.Get("SettingsSavedOperator"),
                    UiText.Get("SettingsSavedTxLimits"), UiText.Get("SettingsSavedAiCredential")),
                "Настройки AI пока не сохранены. Подключение к станции потеряно. Повторите сохранение после восстановления связи.");
            foreach (TransmitBandSelectionItem band in model.TransmitBands) band.IsSelected = band.Name == "20 m";
            window.DataContext = preview;
            TabControl sections = Assert.IsType<TabControl>(window.FindName("SettingsSections"));
            sections.SelectedIndex = section;
            ComboBox languageBox = Assert.IsType<ComboBox>(window.FindName("LanguageComboBox"));
            languageBox.ItemsSource = DesktopLanguageCatalog.GetAvailable(); languageBox.SelectedValue = language;
            FrameworkElement content = Arrange(window, width, height);
            Button save = Assert.IsType<Button>(window.FindName("SaveButton"));
            AssertWithin(save, content, width, height);
            Border status = Assert.IsType<Border>(window.FindName("SaveStatusPanel"));
            AssertWithin(status, content, width, height);
            Assert.True(sections.ActualHeight > 170);
            if (section == 2)
            {
                ItemsControl limits = Assert.IsType<ItemsControl>(window.FindName("TransmitBandLimits"));
                Assert.True(limits.ActualWidth > 300);
                foreach (TextBlock value in FindChildren<TextBlock>(limits).Where(text => text.Text.Contains("/255)", StringComparison.Ordinal)))
                {
                    Rect bounds = value.TransformToAncestor(content).TransformBounds(new Rect(value.RenderSize));
                    Assert.InRange(bounds.Right, 0, width);
                }
                Assert.Equal(0, FindChildren<ScrollViewer>(sections).First().ScrollableWidth);
            }
            Save(content, width, height, $"settings-{width}x{height}-section{section}-{language}{(partialSave ? "-partial" : "")}.png");
            if (section == 2)
            {
                FindChildren<ScrollViewer>(sections).First().ScrollToBottom();
                content.UpdateLayout();
                Save(content, width, height, $"settings-{width}x{height}-limits-{language}.png");
            }
        });
    }

    [Theory]
    [InlineData(640, 440, LaunchRole.Server)]
    [InlineData(640, 440, LaunchRole.Client)]
    [InlineData(840, 720, LaunchRole.Client)]
    public void LaunchProfilesKeepSaveActionVisibleAtSmallSize(int width, int height, LaunchRole role)
    {
        RunSta(() =>
        {
            UiText.ApplyLanguage("ru");
            string directory = Path.Combine(Path.GetTempPath(), "cwcopilot-ui-profiles-" + Guid.NewGuid().ToString("N"));
            LaunchProfileStore store = new(directory);
            LaunchProfile profile = new()
            {
                Name = role == LaunchRole.Server ? "Учебный сервер" : "Учебный клиент",
                Role = role,
                AccessMode = LaunchAccessMode.TrustedNetwork,
                Training = role == LaunchRole.Server,
                HostsTrainingRoom = role == LaunchRole.Server,
                AllowNetwork = role == LaunchRole.Server,
                RustDeskCompatibilityRelay = role == LaunchRole.Client
            };
            store.Save(new LaunchProfileCatalog(1, 0, profile.Id, [profile]));
            try
            {
                LaunchProfilesWindow window = new(store);
                FrameworkElement content = Arrange(window, width, height);
                Button save = Assert.Single(FindChildren<Button>(content), button => Equals(button.Content, UiText.Get("ProductSaveOpen")));
                AssertWithin(save, content, width, height);
                if (height < 500) Assert.Contains(FindChildren<ScrollViewer>(content), scroll => scroll.ScrollableHeight > 0);
                Save(content, width, height, $"profiles-{width}x{height}-{role}.png");
            }
            finally
            {
                foreach (string file in Directory.EnumerateFiles(directory)) File.Delete(file);
                Directory.Delete(directory);
            }
        });
    }

    private static ExpandoObject ClonePublicProperties(object model)
    {
        ExpandoObject result = new();
        IDictionary<string, object?> properties = result;
        foreach (PropertyInfo property in model.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (property.CanRead && property.GetIndexParameters().Length == 0) properties[property.Name] = property.GetValue(model);
        return result;
    }

    private static FrameworkElement Arrange(Window window, int width, int height)
    {
        FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        return content;
    }

    private static void AssertWithin(FrameworkElement element, FrameworkElement content, int width, int height)
    {
        Assert.True(element.ActualWidth > 0 && element.ActualHeight > 0);
        Rect bounds = element.TransformToAncestor(content).TransformBounds(new Rect(element.RenderSize));
        Assert.InRange(bounds.Bottom, 0, height); Assert.InRange(bounds.Right, 0, width);
    }

    private static void Save(FrameworkElement content, int width, int height, string name, int dpi = 96)
    {
        string? directory = Environment.GetEnvironmentVariable("CWCOPILOT_UI_ARTIFACT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        RenderTargetBitmap bitmap = new((int)Math.Ceiling(width * dpi / 96d), (int)Math.Ceiling(height * dpi / 96d),
            dpi, dpi, PixelFormats.Pbgra32); bitmap.Render(content);
        PngBitmapEncoder encoder = new(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream file = File.Create(Path.Combine(directory, name)); encoder.Save(file);
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (T descendant in FindChildren<T>(child)) yield return descendant;
        }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            try { action(); }
            catch (Exception exception) { failure = exception; }
            finally { UiText.ApplyLanguage("system"); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }

    private sealed class EmptyCredentials : IAiCredentialStore
    {
        public string? Read(string credentialId) => null;
        public bool Exists(string credentialId) => false;
        public void Save(string credentialId, string secret) => throw new NotSupportedException();
        public void Delete(string credentialId) => throw new NotSupportedException();
    }
}
