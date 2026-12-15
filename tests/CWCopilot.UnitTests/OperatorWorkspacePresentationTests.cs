using System.Dynamic;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;

namespace CWCopilot.UnitTests;

[Collection("Desktop startup environment")]
public sealed class OperatorWorkspacePresentationTests
{
    [Fact]
    public void StationFooterUsesFriendlyNamesAndTheActualClientRole()
    {
        DesktopStartupConfiguration startup = new(new Uri("http://localhost:7300"), null, false,
            StationProfileName: "Environment node");
        Assert.Equal($"{UiText.Get("WorkspaceStationFallback")} · {UiText.Get("WorkspaceRoleLocal")}",
            MainWindow.BuildStationFooter(startup));
        Assert.Equal($"Synthetic station · {UiText.Get("WorkspaceRoleRemote")}",
            MainWindow.BuildStationFooter(startup with { RemoteAgent = true }, "Synthetic station"));
        Assert.Equal($"Synthetic radio · {UiText.Get("WorkspaceRoleMonitor")}",
            MainWindow.BuildStationFooter(startup with { AgentStationProfileName = "Synthetic radio", ReadOnlyObserver = true }));
    }

    [Theory]
    [InlineData(1440, 900, "receiving")]
    [InlineData(1280, 720, "completed")]
    [InlineData(1024, 768, "receiving")]
    [InlineData(760, 600, "receiving")]
    [InlineData(1326, 816, "busy")]
    [InlineData(760, 600, "busy")]
    [InlineData(1440, 900, "fault")]
    [InlineData(760, 600, "recovery")]
    [InlineData(1440, 900, "saved-draft")]
    public void OperatorWorkspaceRendersReadablePrimarySession(int width, int height, string scenario)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            MainWindow? window = null;
            try
            {
                UiText.ApplyLanguage("ru");
                window = new MainWindow { Width = width, Height = height };
                MainWindowViewModel model = Assert.IsType<MainWindowViewModel>(window.DataContext);
                dynamic preview = new ExpandoObject();
                IDictionary<string, object?> properties = preview;
                foreach (PropertyInfo property in typeof(MainWindowViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    if (property.CanRead && property.GetIndexParameters().Length == 0)
                        properties[property.Name] = property.GetValue(model);
                preview.IsAgentOnline = true;
                preview.HasControl = true;
                preview.IsListening = true;
                preview.IsSemiAutomaticMode = true;
                preview.SelectedRunMode = AgentRunMode.SemiAutomatic;
                preview.RunModeTitle = "Полуавтоматический режим · учебный эфир";
                preview.CqRobotActivity = "ПОЛУАВТОМАТ";
                preview.CqRobotCurrentAction = "Готовлю ответы. Вы можете исправить текст и отправить его.";
                preview.SelectedBand = model.AvailableBands.First(band => band.Name == "20 m");
                preview.BandHint = ((BandSelectionItem)preview.SelectedBand).CwRange;
                preview.IsAutomaticMode = false;
                preview.CanChangeRunMode = true;
                preview.CanEditTransmitSettings = true;
                preview.SendCwCommand = new AsyncRelayCommand(() => Task.CompletedTask, () => scenario != "fault");
                preview.StartListeningCommand = new AsyncRelayCommand(() => Task.CompletedTask);
                preview.StartListeningButtonText = "Приём включён";
                preview.ReleaseControlCommand = new AsyncRelayCommand(() => Task.CompletedTask);
                preview.EmergencyStopCommand = new AsyncRelayCommand(() => Task.CompletedTask);
                preview.HasRadioSafetyFault = scenario == "fault";
                preview.HasStationSessionIssue = scenario == "recovery";
                preview.IsSessionRecoveryAvailable = scenario == "recovery";
                preview.SessionRecoveryNotice = UiText.Get("ServerSessionRecoveryNotice");
                preview.RecoverStationSessionCommand = new AsyncRelayCommand(() => Task.CompletedTask);
                preview.HasSavedSessionDraft = scenario == "saved-draft";
                preview.SavedSessionDraftText = "XX1TEST DE XX0TEST R TNX FER QSO 73 SK";
                preview.RestoreSavedSessionDraftCommand = new AsyncRelayCommand(() => Task.CompletedTask);
                preview.DiscardSavedSessionDraftCommand = new AsyncRelayCommand(() => Task.CompletedTask);
                preview.RadioState = "Учебный трансивер · 14,060000 МГц · CW";
                preview.AudioState = "Приём активен · учебный эфир";
                preview.AudioLevel = "RMS −28 dBFS · peak −12 dBFS";
                preview.AudioRmsPercent = 68d;
                preview.AudioPeakPercent = 86d;
                preview.FrequencyText = "14060000";
                preview.WorkspaceStateTitle = scenario == "fault" ? "Радио требует внимания · TX заблокирован" : "RX · принимаем эфир";
                preview.WorkspaceStateColor = scenario == "fault" ? "#FF7886" : "#42E3BA";
                preview.WorkspaceStateDetail = UiText.Get(scenario == "fault" ? "WorkspaceRadioFaultDetail" : "WorkspaceOperatorListening");
                preview.ControlState = "УПРАВЛЕНИЕ · у вас";
                preview.StationReadinessSummary = "Приём активен. Сигнал для QSO можно выбрать в водопаде.";
                preview.ReceptionSignalSummary = "700 Гц · 20 WPM · 92% уверенности";
                preview.ReceptionPreviewText = "XX0TEST DE XX1TEST UR RST 599 599 BK";
                preview.ReceptionPreviewColor = "#77E6D0";
                preview.ReceptionSelectedToneHz = 700d;
                preview.ReceptionPreviewMorse = "−··− −··− −−−−− / − · ··· − / −·· · / −··− −··− ·−−−−";
                preview.ReceptionEnvelope = Enumerable.Range(0, 400).Select(index => index % 20 < 12 ? 0.8f : 0.03f).ToArray();
                preview.TransmitText = "XX1TEST DE XX0TEST R UR RST 599 599 BK";
                preview.TransmitTextCompleted = "XX1TEST DE XX0TEST";
                preview.TransmitTextCurrent = "";
                preview.TransmitTextPending = " R UR RST 599 599 BK";
                preview.TransmitMorseCompleted = "−··− −··− ·−−−− / − · ··· −";
                preview.TransmitLiveState = "RX · ПЕРЕДАЧИ НЕТ";
                preview.QsoTimelineTitle = scenario == "completed" ? "QSO с XX1TEST завершено" : "QSO с XX1TEST";
                preview.QsoExplanation = scenario == "completed" ? "Прощание подтверждено · связь сохранена в журнал" :
                    "Рапорт получен. Проверьте подготовленный ответ и нажмите «Отправить».";
                preview.QsoRemoteCallsign = "XX1TEST";
                preview.QsoPhaseText = "Обмен рапортами";
                preview.OperatorCallsign = "XX0TEST";
                preview.IsQsoCompletionVisible = scenario == "completed";
                preview.QsoCompletionTitle = "QSO с XX1TEST завершено";
                preview.QsoCompletionDetail = "Прощание подтверждено · связь сохранена в журнал";
                preview.QsoTimelineRows = new[]
                {
                    new QsoTimelineRow("✓ Передано", "CQ CQ DE XX0TEST XX0TEST K", "#91A3B3"),
                    new QsoTimelineRow("✓ Принято", "XX0TEST DE XX1TEST XX1TEST K", "#91A3B3"),
                    new QsoTimelineRow("● Ответ готов · проверьте текст", "XX1TEST DE XX0TEST R UR RST 599 599 BK", "#FFC477"),
                    new QsoTimelineRow("Ожидаем RX · предполагаемый текст", "XX0TEST DE XX1TEST R TU 73 SK", "#72CBB0"),
                    new QsoTimelineRow("Планируем TX · предполагаемый текст", "XX1TEST DE XX0TEST TU 73 SK", "#72CBB0")
                };
                if (scenario == "completed")
                {
                    preview.TransmitText = string.Empty;
                    preview.SendCwCommand = new AsyncRelayCommand(() => Task.CompletedTask, () => false);
                    preview.QsoTimelineRows = new[]
                    {
                        new QsoTimelineRow("✓ Принято", "XX0TEST DE XX1TEST R UR RST 599 599 BK", "#91A3B3"),
                        new QsoTimelineRow("✓ Передано", "XX1TEST DE XX0TEST R TU 73 SK", "#91A3B3"),
                        new QsoTimelineRow("✓ Принято", "XX0TEST DE XX1TEST TU 73 SK", "#91A3B3"),
                        new QsoTimelineRow("QSO с XX1TEST завершено", "Прощание подтверждено · связь сохранена в журнал", "#72CBB0")
                    };
                }
                if (scenario == "busy")
                {
                    preview.WorkspaceStateTitle = UiText.Get("ReceiveBlockedTitle");
                    preview.WorkspaceStateColor = "#FFCB80";
                    preview.ControlState = "Наблюдение";
                    preview.RadioState = "Учебный трансивер · приём выключен";
                    preview.IsListening = false;
                    preview.HasControl = false;
                    preview.ShowReceiveBlock = true;
                    preview.ReceiveBlockReason = UiText.Format("ReceiveOwned", UiText.Get("OwnerRemote") + " · TEST");
                    preview.StationReadinessSummary = preview.ReceiveBlockReason;
                    preview.ControlButtonText = UiText.Get("RequestControl");
                    preview.CanRequestHandoff = true;
                    preview.TakeControlCommand = new AsyncRelayCommand(() => Task.CompletedTask);
                    preview.StartListeningCommand = new AsyncRelayCommand(() => Task.CompletedTask, () => false);
                    preview.StartListeningButtonText = UiText.Get("StartReceive");
                    preview.ReceptionPreviewText = UiText.Get("ReceiveBlockedTitle");
                    preview.ReceptionPreviewMorse = "";
                    preview.ReceptionEnvelope = null;
                }
                window.DataContext = preview;
                AudioSpectrumWaterfallControl spectrum = Assert.IsType<AudioSpectrumWaterfallControl>(window.FindName("AudioSpectrumWaterfall"));
                for (int row = 0; row < 128; row++)
                {
                    double[] bins = Enumerable.Range(0, 192).Select(bin => -82 +
                        (row % 11 < 6 ? 56 : 4) * Math.Exp(-Math.Pow((bin - 44.8) / 1.1, 2)) +
                        (row % 7 < 3 ? 35 : 3) * Math.Exp(-Math.Pow((bin - 69) / 1.5, 2)) +
                        Math.Sin(bin * 2 + row * 5) * 3).ToArray();
                    spectrum.Frame = new AgentAudioVisualizationFrame(-28, -12, 0, 3_000, bins);
                }
                FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                window.ConfigureWorkspaceLayout(width, height);
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();
                RenderTargetBitmap bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                SaveOptionalArtifact(bitmap, $"workspace-{width}x{height}-{scenario}.png");
                Assert.True(spectrum.ActualWidth > 300, $"Водопад должен оставаться читаемым: ширина {spectrum.ActualWidth:0}.");
                Assert.True(spectrum.ActualHeight >= 100);
                Button stop = Assert.IsType<Button>(window.FindName("EmergencyStopButton"));
                Rect stopBounds = stop.TransformToAncestor(content).TransformBounds(new Rect(stop.RenderSize));
                Assert.InRange(stopBounds.Right, 0, content.ActualWidth + 0.5);
                Assert.InRange(stopBounds.Bottom, 0, 110);
                if (scenario == "busy")
                {
                    Border panel = Assert.IsType<Border>(window.FindName("ReceiveBlockPanel"));
                    Button request = Assert.IsType<Button>(window.FindName("ReceiveRequestControlButton"));
                    Assert.Equal(Visibility.Visible, panel.Visibility);
                    Assert.True(request.IsEnabled);
                    Assert.Equal(UiText.Get("RequestControl"), request.Content);
                    Rect bounds = request.TransformToAncestor(panel).TransformBounds(new Rect(request.RenderSize));
                    Assert.InRange(bounds.Bottom, 1, panel.ActualHeight);
                    Assert.InRange(bounds.Right, 1, panel.ActualWidth);
                }
                if (scenario == "saved-draft")
                {
                    Button send = Assert.IsType<Button>(window.FindName("SendCwButton"));
                    Rect sendBounds = send.TransformToAncestor(content).TransformBounds(new Rect(send.RenderSize));
                    Assert.InRange(sendBounds.Bottom, 0, height - 34);
                    Assert.True(send.ActualHeight >= 30);
                }
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Dispose(); UiText.ApplyLanguage("system"); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "Отрисовка интерфейса превысила лимит времени.");
        Assert.Null(failure);
    }

    [Theory]
    [InlineData(760, 560, true)]
    [InlineData(760, 560, false)]
    [InlineData(1080, 740, true)]
    [InlineData(1080, 740, false)]
    public void LogbookEditorAndBackupsRemainReachable(int width, int height, bool editing)
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            LogbookWindow? window = null;
            using HttpClient http = new();
            try
            {
                UiText.ApplyLanguage("ru");
                window = new LogbookWindow(new AgentApiClient(http, new Uri("http://127.0.0.1:1"))) { Width = width, Height = height };
                LogbookManagementViewModel model = Assert.IsType<LogbookManagementViewModel>(window.DataContext);
                dynamic preview = new ExpandoObject();
                IDictionary<string, object?> properties = preview;
                foreach (PropertyInfo property in typeof(LogbookManagementViewModel).GetProperties(BindingFlags.Public | BindingFlags.Instance))
                    if (property.CanRead && property.GetIndexParameters().Length == 0)
                        properties[property.Name] = property.GetValue(model);
                preview.IsEditing = editing;
                preview.Summary = "Всего 12 связей · найдено 12";
                preview.Notice = editing ? "Исправления сохранятся после нажатия «Сохранить»." : "Резервные копии хранятся на станции.";
                preview.PageSummary = "Страница 1 из 1";
                preview.CanEdit = true;
                preview.CanImport = !editing;
                preview.CanBrowse = !editing;
                preview.CanTransfer = !editing;
                preview.EditCallsign = "XX1TEST";
                preview.EditDateUtc = "2026-01-01 12:34:56";
                preview.EditFrequency = "14.060";
                preview.EditMode = "CW";
                preview.EditRstSent = "599";
                preview.EditRstReceived = "579";
                preview.EditComment = "Учебная связь. Данные синтетические.";
                preview.Records = Enumerable.Range(1, 12).Select(index => new LogbookRecord("synthetic-" + index,
                    DateTimeOffset.UnixEpoch.AddMinutes(index), $"XX{index % 9}TEST", 14.060m, "CW", "599", "579", "XX0TEST", "Учебная связь")).ToArray();
                preview.Backups = new[] { new LogbookBackup("synthetic-backup", DateTimeOffset.UnixEpoch, 4096) };
                window.DataContext = preview;
                FrameworkElement content = Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                if (!editing)
                    foreach (Expander expander in FindChildren<Expander>(content)) expander.IsExpanded = true;
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();
                RenderTargetBitmap bitmap = new(width, height, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(content);
                SaveOptionalArtifact(bitmap, $"logbook-{width}x{height}-{(editing ? "editor" : "backups")}.png");
                TextBox search = Assert.IsType<TextBox>(window.FindName("SearchBox"));
                if (!editing) Assert.True(search.ActualWidth >= 200);
                else
                {
                    Button save = Assert.IsType<Button>(window.FindName("SaveRecordButton"));
                    Button cancel = Assert.IsType<Button>(window.FindName("CancelRecordButton"));
                    foreach (Button button in new[] { save, cancel })
                    {
                        Assert.True(button.ActualWidth > 60 && button.ActualHeight >= 30);
                        Rect bounds = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
                        Assert.InRange(bounds.Bottom, 0, height);
                        Assert.InRange(bounds.Right, 0, width);
                    }
                }
                Assert.True(FindChildren<DataGrid>(content).Single().ActualHeight >= 80, "Журнал должен оставаться видимым вместе с панелью копий.");
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Dispose(); UiText.ApplyLanguage("system"); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        Assert.Null(failure);
    }

    private static IEnumerable<T> FindChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            if (child is T target) yield return target;
            foreach (T nested in FindChildren<T>(child)) yield return nested;
        }
    }

    private static void SaveOptionalArtifact(BitmapSource bitmap, string name)
    {
        string? output = Environment.GetEnvironmentVariable("CWCOPILOT_UI_ARTIFACT_DIRECTORY");
        if (string.IsNullOrWhiteSpace(output)) return;
        Directory.CreateDirectory(output);
        PngBitmapEncoder encoder = new();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using FileStream file = File.Create(Path.Combine(output, name));
        encoder.Save(file);
    }
}
