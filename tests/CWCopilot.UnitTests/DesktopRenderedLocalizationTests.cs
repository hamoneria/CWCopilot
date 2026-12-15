using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using CWCopilot.Agent.Client;
using CWCopilot.AI;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;
using CWCopilot.Runtime.Qso;
using CWCopilot.Storage.Credentials;
using CWCopilot.Storage.Settings;

namespace CWCopilot.UnitTests;

[CollectionDefinition(
    DesktopLocalizationTestGroup.Name,
    DisableParallelization = true)]
public sealed class DesktopLocalizationTestGroup
{
    public const string Name = "Desktop rendered localization";
}

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class DesktopRenderedLocalizationTests
{
    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void ClosingDuringLoadedNeverRaisesDispatcherException(
        string cultureName)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            List<Exception> dispatcherFailures = [];
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            DispatcherUnhandledExceptionEventHandler handler = (_, eventArgs) =>
            {
                dispatcherFailures.Add(eventArgs.Exception);
                // Keep the stress loop running, then fail with every captured exception.
                eventArgs.Handled = true;
            };
            dispatcher.UnhandledException += handler;
            try
            {
                UiText.ApplyLanguage(cultureName);
                // Six close-during-load cycles per language exercise the race
                // without making the test duration depend on slow CI machines.
                for (int attempt = 0; attempt < 6; attempt++)
                {
                    using TcpListener stalledAgent = new(IPAddress.Loopback, 0);
                    stalledAgent.Start();
                    int port = ((IPEndPoint)stalledAgent.LocalEndpoint).Port;
                    Task<TcpClient> accepted = stalledAgent.AcceptTcpClientAsync();
                    MainWindow window = new(CreateStartupConfiguration(port));
                    try
                    {
                        window.Show();
                        PumpDispatcher(TimeSpan.FromMilliseconds(15));
                        window.Close();
                        for (int closeWait = 0;
                             window.IsVisible && closeWait < 20;
                             closeWait++)
                        {
                            PumpDispatcher(TimeSpan.FromMilliseconds(50));
                        }

                        Assert.False(
                            window.IsVisible,
                            $"MainWindow remained visible after close attempt {attempt}.");
                    }
                    finally
                    {
                        window.Dispose();
                        if (accepted.IsCompletedSuccessfully)
                        {
                            accepted.Result.Dispose();
                        }
                    }
                }

                Assert.True(
                    dispatcherFailures.Count == 0,
                    "Dispatcher exceptions during close:" + Environment.NewLine +
                    string.Join(
                        Environment.NewLine,
                        dispatcherFailures.Select(static exception => exception.ToString())));
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                dispatcher.UnhandledException -= handler;
                UiText.UseCurrentCultureForTests();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(
            thread.Join(TimeSpan.FromSeconds(60)),
            "Close-during-load lifecycle stress test timed out.");
        Assert.Null(failure);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("de")]
    [InlineData("ru")]
    public void EveryRenderedDesktopWindowMatchesSelectedInterfaceLanguage(
        string cultureName)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            CultureInfo previousUi = CultureInfo.CurrentUICulture;
            CultureInfo previous = CultureInfo.CurrentCulture;
            string directory = Path.Combine(
                Path.GetTempPath(),
                $"cwcopilot-rendered-l10n-{Guid.NewGuid():N}");
            Directory.CreateDirectory(directory);
            try
            {
                UiText.ApplyLanguage(cultureName);
                // WPF dispatcher callbacks may restore the Windows culture that
                // was active before async application startup completed. The
                // configured Desktop language must remain authoritative.
                CultureInfo dispatcherCulture = CultureInfo.GetCultureInfo("ru");
                CultureInfo.CurrentUICulture = dispatcherCulture;
                CultureInfo.CurrentCulture = dispatcherCulture;
                RenderAndAssertEveryWindow(directory, cultureName);
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                UiText.UseCurrentCultureForTests();
                CultureInfo.CurrentUICulture = previousUi;
                CultureInfo.CurrentCulture = previous;
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch (IOException)
                {
                    // A failed assertion is more useful than cleanup noise.
                }
                catch (UnauthorizedAccessException)
                {
                    // A failed assertion is more useful than cleanup noise.
                }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        Assert.True(
            thread.Join(TimeSpan.FromSeconds(60)),
            "Rendered localization acceptance test timed out.");
        Assert.Null(failure);
    }

    private static void RenderAndAssertEveryWindow(
        string directory,
        string cultureName)
    {
        List<string> failures = [];
        MainWindow mainWindow = new(
            new DesktopStartupConfiguration(
                new Uri("http://127.0.0.1:7310"),
                AccessToken: null,
                RemoteAgent: false,
                StationProfileId: "synthetic-node",
                StationProfileName: "Synthetic node",
                AgentStationProfileId: "synthetic-station",
                AgentStationProfileName: "Synthetic station"));
        using TestWindowScope main = Show(mainWindow);
        CheckLocalized(main.Window, "MainWindow", cultureName, failures);
        AssertRadioModeIsVisible(mainWindow);
        AssertTransmitVisualizationBindingsSurviveLocalization(mainWindow);

        SimulatedAgentApiClient agent = new();
        DesktopLanguageSettingsStore languageStore =
            new(Path.Combine(directory, "settings", "language.json"));
        languageStore.SaveAsync(new DesktopLanguageSettings(cultureName))
            .GetAwaiter()
            .GetResult();
        AiProviderSettingsStore aiSettingsStore =
            new(Path.Combine(directory, "settings", "ai.json"));
        SettingsWindow settingsWindow = new(
            agent,
            diagnosticLog: null,
            existingLeaseToken: null,
            cwStylePreferencesStore: null,
            focusCwStyle: false,
            languageStore,
            aiSettingsStore,
            new MemoryAiCredentialStore(),
            aiConnectionTester: null);
        settingsWindow.Height = SystemParameters.WorkArea.Height + 300;
        using TestWindowScope settings = Show(settingsWindow);
        Rect settingsWorkArea = DesktopWindowWorkArea.Get(settingsWindow);
        Assert.True(settingsWindow.ActualHeight <= settingsWorkArea.Height + 1);
        Button saveButton = Assert.IsType<Button>(settingsWindow.FindName("SaveButton"));
        Rect saveBounds = saveButton.TransformToAncestor(settingsWindow).TransformBounds(
            new Rect(saveButton.RenderSize));
        Assert.True(saveBounds.Bottom <= settingsWindow.ActualHeight);
        Assert.True(saveBounds.Right <= settingsWindow.ActualWidth);
        Assert.True(saveBounds.Height > 0);
        CheckLocalized(settings.Window, "SettingsWindow", cultureName, failures);
        AssertSettingsScreenshotStrings(settingsWindow, cultureName);
        AssertSettingsUserDataIsNotTranslated(settingsWindow);

        using TestWindowScope logbook = Show(new LogbookWindow(agent));
        CheckLocalized(logbook.Window, "LogbookWindow", cultureName, failures);

        CWCopilotDataPaths connectionPaths = CWCopilotDataPaths.Resolve(directory);
        DesktopConnectionSettingsStore connectionStore = new(
            Path.Combine(
                connectionPaths.UserSettingsDirectory,
                "desktop-connection.json"));
        connectionStore.SaveAsync(new DesktopConnectionSettings(
                StationProfileId: "synthetic-node",
                StationProfileName: "Synthetic node",
                StationProfiles:
                [
                    new DesktopStationProfile(
                        "synthetic-node",
                        "Synthetic node")
                ]))
            .GetAwaiter()
            .GetResult();
        using TestWindowScope connection =
            Show(new ConnectionSettingsWindow(directory));
        CheckLocalized(connection.Window, "ConnectionSettingsWindow", cultureName, failures);

        using TestWindowScope stations =
            Show(new StationProfilesWindow(agent, leaseToken: null));
        CheckLocalized(stations.Window, "StationProfilesWindow", cultureName, failures);
        AssertVirtualStationProfileIsRendered(stations.Window);

        using TestWindowScope notifications =
            Show(new NotificationSettingsWindow(directory));
        CheckLocalized(
            notifications.Window,
            "NotificationSettingsWindow",
            cultureName,
            failures);

        StartupWindow startupWindow = new();
        using TestWindowScope startup = Show(startupWindow);
        foreach (string key in new[]
                 {
                     "CheckingLocalPackage",
                     "StartupCheckingAgentConnection",
                     "StartupAgentReady",
                     "StartupCheckingRadioSettings",
                     "StartupCheckingComponents",
                     "StartupStartingLocalAgent",
                     "StartupRustDeskCompatibility"
                 })
        {
            startupWindow.SetStatus(UiText.Get(key));
            PumpDispatcher(TimeSpan.FromMilliseconds(20));
            CheckLocalized(
                startup.Window,
                $"StartupWindow/{key}",
                cultureName,
                failures);
        }
        agent.DisposeAsync().AsTask().GetAwaiter().GetResult();
        Assert.True(
            failures.Count == 0,
            "Rendered windows contain untranslated text:" +
            Environment.NewLine +
            string.Join(Environment.NewLine, failures));
    }

    private static DesktopStartupConfiguration CreateStartupConfiguration(int port) =>
        new(
            new Uri($"http://127.0.0.1:{port}"),
            AccessToken: null,
            RemoteAgent: false,
            StationProfileId: "synthetic-node",
            StationProfileName: "Synthetic node",
            AgentStationProfileId: "synthetic-station",
            AgentStationProfileName: "Synthetic station");

    private static TestWindowScope Show(Window window)
    {
        window.ShowActivated = false;
        window.Show();
        PumpDispatcher(TimeSpan.FromMilliseconds(500));
        window.Measure(new Size(
            double.IsNaN(window.Width) ? 1100 : window.Width,
            double.IsNaN(window.Height) ? 800 : window.Height));
        window.Arrange(new Rect(
            0,
            0,
            double.IsNaN(window.Width) ? 1100 : window.Width,
            double.IsNaN(window.Height) ? 800 : window.Height));
        window.UpdateLayout();
        PumpDispatcher(TimeSpan.FromMilliseconds(100));
        return new TestWindowScope(window);
    }

    private static void CheckLocalized(
        Window window,
        string windowName,
        string cultureName,
        List<string> failures)
    {
        List<string> visibleText = CollectOperatorText(window);
        if (cultureName.Equals("ru", StringComparison.OrdinalIgnoreCase))
        {
            if (!visibleText.Any(static text => Regex.IsMatch(text, "[А-Яа-яЁё]")))
            {
                failures.Add($"{windowName}: Russian UI contains no Cyrillic operator text.");
            }
            return;
        }

        string[] untranslated = visibleText
            .Where(static text => Regex.IsMatch(text, "[А-Яа-яЁё]"))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        foreach (string text in untranslated)
        {
            failures.Add($"{windowName}: {text}");
        }
    }

    private static void AssertSettingsScreenshotStrings(
        SettingsWindow window,
        string cultureName)
    {
        List<string> text = CollectOperatorText(window);
        string[] expected = cultureName switch
        {
            "de" =>
            [
                "CWCopilot-Einstellungen",
                "Einstellungen",
                "Oberflächensprache",
                "Beim Speichern einer neuen Sprache wird Desktop automatisch neu gestartet.",
                "Benachrichtigungen…",
                "Operator",
                "CW-Gabestil"
            ],
            "ru" =>
            [
                "Настройки CWCopilot",
                "Настройки",
                "Язык интерфейса",
                "При сохранении нового языка Desktop автоматически перезапустится.",
                "Уведомления…",
                "Оператор",
                "Стиль передачи CW"
            ],
            _ =>
            [
                "CWCopilot settings",
                "Settings",
                "Interface language",
                "Saving a new language restarts Desktop automatically.",
                "Notifications…",
                "Operator",
                "CW sending style"
            ]
        };
        foreach (string expectedText in expected)
        {
            Assert.Contains(expectedText, text);
        }
    }

    private static void AssertSettingsUserDataIsNotTranslated(SettingsWindow window)
    {
        SettingsWindowViewModel viewModel =
            Assert.IsType<SettingsWindowViewModel>(window.DataContext);
        viewModel.Callsign = "XX0TEST";
        viewModel.OperatorName = "Настройки";
        viewModel.Qth = "Ручной";
        viewModel.Locator = "AA00aa";
        viewModel.Country = "Оператор";
        viewModel.City = "Город";

        UiLocalizer.Apply(window);
        PumpDispatcher(TimeSpan.FromMilliseconds(50));

        Assert.Equal("XX0TEST", viewModel.Callsign);
        Assert.Equal("Настройки", viewModel.OperatorName);
        Assert.Equal("Ручной", viewModel.Qth);
        Assert.Equal("AA00aa", viewModel.Locator);
        Assert.Equal("Оператор", viewModel.Country);
        Assert.Equal("Город", viewModel.City);
    }

    private static void AssertTransmitVisualizationBindingsSurviveLocalization(
        MainWindow window)
    {
        MainWindowViewModel viewModel =
            Assert.IsType<MainWindowViewModel>(window.DataContext);
        viewModel.TransmitWpmText = "20";
        viewModel.ApplyCqRobotProgress(
            new QsoRobotAgentProgress(
                "transmitting_cq",
                CqCallsSent: 0,
                MaximumCqCalls: 1,
                SuggestionKind: CWCopilot.Domain.Qso.QsoSuggestionKind.CallCq,
                TransmitText: "CQ DE XX0TEST"));

        // Reproduce every localization phase used by production. A localizer
        // must never replace a TextBlock containing data-bound Run elements.
        UiLocalizer.Apply(window);
        UiLocalizer.Apply(window);
        viewModel.StartTransmitVisualizationFromHardware();
        viewModel.ApplyTransmitVisualizationFrame(TimeSpan.FromSeconds(1));
        PumpDispatcher(TimeSpan.FromMilliseconds(50));

        Assert.Contains(
            "CQ DE XX0TEST",
            window.TransmitLiveTextBlock.Text,
            StringComparison.Ordinal);
        Assert.Matches(
            "[.-]",
            window.TransmitLiveMorseTextBlock.Text);
        Assert.True(window.TransmitLiveProgressBar.Value > 0);
        Assert.True(viewModel.IsTransmitLiveActive);
    }

    private static void AssertRadioModeIsVisible(MainWindow window)
    {
        MainWindowViewModel viewModel =
            Assert.IsType<MainWindowViewModel>(window.DataContext);

        Assert.Equal(AgentRadioMode.Cw, window.RadioModeComboBox.SelectedItem);
        UiLocalizer.Apply(window);
        Assert.Equal(AgentRadioMode.Cw, window.RadioModeComboBox.SelectedItem);
        UiLocalizer.Apply(window);
        window.RadioModeComboBox.UpdateLayout();
        PumpDispatcher(TimeSpan.FromMilliseconds(50));

        Assert.Equal(AgentRadioMode.Cw, viewModel.SelectedMode);
        Assert.Equal(AgentRadioMode.Cw, window.RadioModeComboBox.SelectedItem);
        Assert.Contains(
            "Cw",
            CollectOperatorText(window.RadioModeComboBox),
            StringComparer.Ordinal);
    }

    private static void AssertVirtualStationProfileIsRendered(Window window)
    {
        ComboBox[] comboBoxes = CollectElements<ComboBox>(window).ToArray();
        Assert.Equal(2, comboBoxes.Length);

        ComboBox radioModel = Assert.Single(
            comboBoxes,
            comboBox =>
                comboBox.SelectedItem?.GetType().Name == "RadioModelChoice");
        Assert.NotNull(radioModel.SelectedItem);
        Assert.Equal(
            "virtual-cw",
            radioModel.SelectedItem.GetType()
                .GetProperty("Id")!
                .GetValue(radioModel.SelectedItem));
        Assert.False(radioModel.IsEnabled);
    }

    private static void PumpDispatcher(TimeSpan duration)
    {
        DispatcherFrame frame = new();
        DispatcherTimer timer = new(
            duration,
            DispatcherPriority.Background,
            (_, _) => frame.Continue = false,
            Dispatcher.CurrentDispatcher);
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static List<string> CollectOperatorText(DependencyObject root)
    {
        List<string> values = [];
        HashSet<DependencyObject> visited =
            new(ReferenceEqualityComparer.Instance);
        Visit(root, visited, values);
        return values;
    }

    private static IEnumerable<T> CollectElements<T>(DependencyObject root)
        where T : DependencyObject
    {
        HashSet<DependencyObject> visited =
            new(ReferenceEqualityComparer.Instance);
        Queue<DependencyObject> pending = new();
        pending.Enqueue(root);
        while (pending.TryDequeue(out DependencyObject? current))
        {
            if (!visited.Add(current))
            {
                continue;
            }
            if (current is T match)
            {
                yield return match;
            }
            try
            {
                int visualChildren =
                    System.Windows.Media.VisualTreeHelper.GetChildrenCount(current);
                for (int index = 0; index < visualChildren; index++)
                {
                    pending.Enqueue(
                        System.Windows.Media.VisualTreeHelper.GetChild(current, index));
                }
            }
            catch (InvalidOperationException)
            {
                // FrameworkContentElement has no visual children.
            }
            foreach (object child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject dependencyChild)
                {
                    pending.Enqueue(dependencyChild);
                }
            }
        }
    }

    private static void Visit(
        DependencyObject root,
        HashSet<DependencyObject> visited,
        List<string> values)
    {
        if (!visited.Add(root))
        {
            return;
        }

        switch (root)
        {
            case Window window:
                Add(window.Title);
                break;
            case TextBlock textBlock:
                Add(textBlock.Text);
                break;
            case Run run:
                Add(run.Text);
                break;
            case HeaderedContentControl headeredContent when
                headeredContent.Header is string header:
                Add(header);
                break;
            case HeaderedItemsControl headeredItems when
                headeredItems.Header is string header:
                Add(header);
                break;
            case ContentControl contentControl when
                contentControl.Content is string content:
                Add(content);
                break;
        }

        if (root is FrameworkElement element)
        {
            if (element.ToolTip is string toolTip)
            {
                Add(toolTip);
            }
            else if (element.ToolTip is DependencyObject toolTipObject)
            {
                Visit(toolTipObject, visited, values);
            }
            if (element.ContextMenu is DependencyObject contextMenu)
            {
                Visit(contextMenu, visited, values);
            }
        }

        if (root is ItemsControl itemsControl)
        {
            foreach (object item in itemsControl.Items)
            {
                if (item is string itemText)
                {
                    Add(itemText);
                }
                else if (item is DependencyObject dependencyItem)
                {
                    Visit(dependencyItem, visited, values);
                }
            }
        }

        try
        {
            int visualChildren =
                System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < visualChildren; index++)
            {
                Visit(
                    System.Windows.Media.VisualTreeHelper.GetChild(root, index),
                    visited,
                    values);
            }
        }
        catch (InvalidOperationException)
        {
            // FrameworkContentElement has no visual children.
        }

        foreach (object child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is DependencyObject dependencyChild)
            {
                Visit(dependencyChild, visited, values);
            }
        }

        void Add(string? text)
        {
            if (!string.IsNullOrWhiteSpace(text))
            {
                values.Add(text.Trim());
            }
        }
    }

    private sealed class TestWindowScope(Window window) : IDisposable
    {
        public Window Window { get; } = window;

        public void Dispose()
        {
            Window.Close();
            PumpDispatcher(TimeSpan.FromMilliseconds(250));
            if (Window is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }

    private sealed class MemoryAiCredentialStore : IAiCredentialStore
    {
        private readonly Dictionary<string, string> _values =
            new(StringComparer.Ordinal);

        public string? Read(string credentialId) =>
            _values.TryGetValue(credentialId, out string? value) ? value : null;

        public void Save(string credentialId, string secret) =>
            _values[credentialId] = secret;

        public void Delete(string credentialId) => _values.Remove(credentialId);

        public bool Exists(string credentialId) => _values.ContainsKey(credentialId);
    }
}
