using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Domain.Telegraphy;

namespace CWCopilot.Desktop;

public partial class MainWindow
{
    private bool _followQsoProgress = true;
    private bool _qsoScrollPending;

    internal static string BuildStationFooter(DesktopStartupConfiguration startup, string? launchProfileName = null,
        bool monitorOnly = false)
    {
        string? name = UserStationName(startup.AgentStationProfileName) ?? UserStationName(launchProfileName) ??
            UserStationName(startup.StationProfileName);
        name ??= UiText.Get("WorkspaceStationFallback");
        string role = UiText.Get(startup.IsTraining ? "ProductTrainingBadge" :
            startup.ReadOnlyObserver || monitorOnly ? "WorkspaceRoleMonitor" :
            startup.RemoteAgent ? "WorkspaceRoleRemote" : "WorkspaceRoleLocal");
        return $"{name} · {role}";
    }

    private static string? UserStationName(string? name) => string.IsNullOrWhiteSpace(name) ||
        name.Equals("Primary station", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Primary node", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Environment node", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("default", StringComparison.OrdinalIgnoreCase) ? null : name.Trim();

    private void OnMonitoringStateChanged(object? sender, PropertyChangedEventArgs eventArgs)
    {
        if (eventArgs.PropertyName is nameof(ViewModels.MainWindowViewModel.IsListening) or nameof(ViewModels.MainWindowViewModel.IsAgentOnline))
            AudioMonitorActions.SetReceiveState(_viewModel.IsAgentOnline && _viewModel.IsListening);
    }

    private void OnQsoRowsChanged(object? sender, NotifyCollectionChangedEventArgs eventArgs)
    {
        if (!_followQsoProgress || _qsoScrollPending || _disposed || _isClosing) return;
        _qsoScrollPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _qsoScrollPending = false;
            if (!_followQsoProgress || _disposed || _isClosing) return;
            int target = 0;
            for (int index = 0; index < _viewModel.QsoTimelineRows.Count; index++)
            {
                var row = _viewModel.QsoTimelineRows[index];
                if (row.Color == "#FFC477" || row.Label == _viewModel.QsoCompletionTitle)
                {
                    target = index;
                    break;
                }
            }
            if (QsoTimelineItems.ItemContainerGenerator.ContainerFromIndex(target) is FrameworkElement item)
                QsoTimelineScroll.ScrollToVerticalOffset(Math.Max(0, item.TranslatePoint(new Point(0, 0), QsoTimelineItems).Y - 6));
        });
    }

    private void OnQsoPreviewMouseWheel(object sender, MouseWheelEventArgs eventArgs) => SuspendQsoFollowing();

    private void OnQsoProgressScrollChanged(object sender, ScrollChangedEventArgs eventArgs)
    {
        if (Mouse.LeftButton == MouseButtonState.Pressed && eventArgs.VerticalChange != 0) SuspendQsoFollowing();
    }

    private void SuspendQsoFollowing()
    {
        _followQsoProgress = false;
        FollowQsoButton.Visibility = Visibility.Visible;
    }

    private void OnFollowQsoClick(object sender, RoutedEventArgs eventArgs)
    {
        _followQsoProgress = true;
        FollowQsoButton.Visibility = Visibility.Collapsed;
        OnQsoRowsChanged(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private void OnWorkspaceSizeChanged(object sender, SizeChangedEventArgs eventArgs) =>
        ConfigureWorkspaceLayout(ActualWidth, ActualHeight);

    internal void ConfigureWorkspaceLayout(double width, double height)
    {
        if (WorkspaceColumns is null || SessionPanel is null || RadioPanel is null || OperatorPanel is null) return;
        bool compact = width < 1160;
        bool scrollWorkspace = compact || height < 820;
        bool narrow = width < 820;
        WorkspaceJumps.Visibility = scrollWorkspace ? Visibility.Visible : Visibility.Collapsed;
        AgentTransportText.MaxWidth = narrow ? 150 : 350;
        WorkspaceScroller.VerticalScrollBarVisibility = scrollWorkspace ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        WorkspaceColumns.ColumnDefinitions[0].Width = new GridLength(compact ? 230 : 250);
        WorkspaceColumns.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
        WorkspaceColumns.ColumnDefinitions[2].Width = compact ? new GridLength(0) : new GridLength(300);
        Grid.SetRow(SessionPanel, 0);
        Grid.SetColumn(SessionPanel, narrow ? 0 : 1);
        Grid.SetColumnSpan(SessionPanel, narrow ? 2 : 1);
        SessionPanel.Margin = narrow ? new Thickness(0, 0, 0, 12) : new Thickness(12, 0, compact ? 0 : 12, 0);
        SessionPanel.Height = scrollWorkspace ? 620 : double.NaN;
        Grid.SetRow(RadioPanel, narrow ? 1 : 0);
        Grid.SetColumn(RadioPanel, 0);
        RadioPanel.Height = scrollWorkspace ? 620 : double.NaN;
        Grid.SetRow(OperatorPanel, compact ? 1 : 0);
        Grid.SetColumn(OperatorPanel, compact ? narrow ? 1 : 0 : 2);
        Grid.SetColumnSpan(OperatorPanel, compact && !narrow ? 2 : 1);
        OperatorPanel.Height = scrollWorkspace ? 620 : double.NaN;
        OperatorPanel.Margin = compact ? new Thickness(narrow ? 12 : 0, narrow ? 0 : 12, 0, 0) : new Thickness(0);
    }

    private void OnJumpToAir(object sender, RoutedEventArgs args) =>
        WorkspaceScroller.ScrollToTop();

    private void OnJumpToRadio(object sender, RoutedEventArgs args)
    {
        RadioPanel.ScrollToTop();
        RadioPanel.BringIntoView(new Rect(0, 0, 1, 1));
    }

    private void OnJumpToDraft(object sender, RoutedEventArgs args) => FocusDraft();

    private void FocusDraft()
    {
        TransmitEditor.BringIntoView();
        TransmitEditor.Focus();
    }

    private void OnLongDraftChanged(object sender, TextChangedEventArgs args)
    {
        if (DraftParts is not null) DraftParts.ItemsSource = null;
    }

    private void OnTransliterateDraft(object sender, RoutedEventArgs args)
    {
        string converted = CwDraftComposer.Transliterate(LongDraft.Text);
        if (converted.Length <= LongDraft.MaxLength) LongDraft.Text = converted;
        else MessageBox.Show(this, UiText.Get("DraftInvalid"));
    }

    private void OnSplitDraft(object sender, RoutedEventArgs args)
    {
        DraftParts.ItemsSource = null;
        try
        {
            DraftParts.ItemsSource = CwDraftComposer.Split(LongDraft.Text, _viewModel.EffectiveTransmitWpm,
                _viewModel.EffectiveUseHumanizedCwTiming, AgentProtocol.MaximumConfirmedCwCharacters,
                TimeSpan.FromSeconds(AgentProtocol.MaximumConfirmedCwDurationSeconds));
            DraftParts.SelectedIndex = 0;
        }
        catch (ArgumentException) { MessageBox.Show(this, UiText.Get("DraftInvalid")); }
    }

    private void OnUseDraftPart(object sender, RoutedEventArgs args)
    {
        if (DraftParts.SelectedItem is string part) StageDraft(part);
    }

    private void OnDraftTemplate(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string template }) StageDraft(template);
    }

    private void StageDraft(string template)
    {
        if (!_viewModel.CanEditTransmitSettings || _viewModel.IsAutomaticMode) return;
        string? text = template switch
        {
            "repeat" => _viewModel.LastConfirmedManualText,
            "cq" => $"CQ CQ DE {_viewModel.OperatorCallsign} {_viewModel.OperatorCallsign} K",
            _ => template
        };
        if (string.IsNullOrWhiteSpace(text)) { MessageBox.Show(this, UiText.Get("DraftNoRepeat")); return; }
        string before = _viewModel.TransmitText;
        if (!string.IsNullOrWhiteSpace(before) && before != text &&
            MessageBox.Show(this, UiText.Get("DraftReplace"), Title, MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (_viewModel.TransmitText != before || !_viewModel.CanEditTransmitSettings || _viewModel.IsAutomaticMode) return;
        _viewModel.TransmitText = text;
        FocusDraft();
    }

    private void OnWorkspaceKeyDown(object sender, KeyEventArgs eventArgs)
    {
        if (_viewModel is null) return;
        if (Keyboard.Modifiers == ModifierKeys.None && eventArgs.Key is Key.F4 or Key.F7 or Key.F8 &&
            _viewModel.CanEditTransmitSettings && !_viewModel.IsAutomaticMode)
        {
            eventArgs.Handled = true;
            if (eventArgs.IsRepeat) return;
            if (eventArgs.Key == Key.F4)
            {
                DraftTools.IsExpanded = true;
                LongDraft.Focus();
            }
            else StageDraft(eventArgs.Key == Key.F7 ? "repeat" : "cq");
        }
        else if (eventArgs.Key == Key.F6)
        {
            FocusDraft();
            eventArgs.Handled = true;
        }
        else if (eventArgs.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control &&
                 _viewModel.SendCwCommand.CanExecute(null))
        {
            if (!eventArgs.IsRepeat) _viewModel.SendCwCommand.Execute(null);
            eventArgs.Handled = true;
        }
        else if (eventArgs.Key == Key.Escape &&
                 (_viewModel.IsStationTransmitting || _viewModel.HasRadioSafetyFault) &&
                 _viewModel.EmergencyStopCommand.CanExecute(null) &&
                 !(Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true }))
        {
            _viewModel.EmergencyStopCommand.Execute(null);
            eventArgs.Handled = true;
        }
    }

    private async void OnSpectrumFrequencySelected(object? sender, SpectrumFrequencySelectedEventArgs eventArgs) =>
        await _viewModel.SelectReceptionToneAsync(eventArgs.FrequencyHz).ConfigureAwait(true);

    private async void OnAutomaticToneClick(object sender, RoutedEventArgs eventArgs) =>
        await _viewModel.SelectReceptionToneAsync(null).ConfigureAwait(true);
}
