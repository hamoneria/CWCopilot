using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;

namespace CWCopilot.Desktop;

internal partial class AutomationPolicyWindow : Window
{
    private readonly MainWindowViewModel _model;
    private readonly StationAutomationPolicyEditor _editor;
    private readonly StationAutomationSettings _baseline;
    private readonly string _stationId;
    private bool _saving;
    private long _lastDecision = -1;

    public AutomationPolicyWindow(MainWindowViewModel model)
    {
        _model = model;
        _stationId = model.StationPolicySnapshot?.StationProfileId ?? string.Empty;
        _baseline = model.CurrentPolicySettings;
        _editor = new(_baseline);
        InitializeComponent();
        List<TimeZoneInfo> zones = TimeZoneInfo.GetSystemTimeZones().ToList();
        if (!zones.Exists(zone => zone.Id == _editor.TimeZoneId) &&
            TimeZoneInfo.TryFindSystemTimeZoneById(_editor.TimeZoneId, out TimeZoneInfo? savedZone))
            zones.Insert(0, savedZone);
        Zone.ItemsSource = zones;
        DataContext = _editor;
        RefreshState();
        _model.PropertyChanged += ModelChanged;
        Closed += (_, _) => _model.PropertyChanged -= ModelChanged;
    }

    private void ModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(MainWindowViewModel.StationPolicySnapshot) or nameof(MainWindowViewModel.HasControl)
            or nameof(MainWindowViewModel.IsAgentOnline) or nameof(MainWindowViewModel.ControlState))
            RefreshState();
    }

    private void RefreshState()
    {
        bool sameStation = _model.StationPolicySnapshot?.StationProfileId == _stationId;
        bool editable = !_saving && sameStation && _model.CanEditAutomationPolicy;
        EditorPanel.IsEnabled = editable;
        SaveButton.IsEnabled = editable;
        SaveButton.Content = UiText.Get(_model.HasControl ? "Save" : "AutomationTakeControlSave");
        if (!sameStation) Status.Text = UiText.Get("AutomationChanged");
        else if (!editable && !_saving) Status.Text = UiText.Get("AutomationReadOnly");
        else if (Status.Text == UiText.Get("AutomationReadOnly")) Status.Text = string.Empty;
        AddWindowButton.IsEnabled = _editor.Windows.Count < 28;
        IReadOnlyList<StationAutomationDecision> decisions = _model.StationPolicySnapshot?.Decisions ?? [];
        long last = decisions.Count == 0 ? 0 : decisions[^1].Sequence;
        if (last == _lastDecision) return;
        _lastDecision = last;
        Decisions.ItemsSource = decisions.Count == 0 ? [UiText.Get("AutomationDecisionsEmpty")] :
            decisions.Reverse().Take(24).Select(item =>
                $"{item.TimestampUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}  {item.Callsign}  {UiText.DescribeDecision(item.Code)}").ToArray();
    }

    private void AddWindow(object sender, RoutedEventArgs args)
    {
        if (_editor.Windows.Count < 28) _editor.AddWindow();
        RefreshState();
    }

    private void RemoveWindow(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: StationAutomationPolicyEditor.WindowRow row }) _editor.Windows.Remove(row);
        RefreshState();
    }

    private async void Save(object sender, RoutedEventArgs args)
    {
        if (_saving || !_model.CanEditAutomationPolicy) return;
        _saving = true;
        RefreshState();
        try
        {
            await _model.SaveAutomationPolicyAsync(_stationId, _baseline, _editor).ConfigureAwait(true);
            if (IsVisible) Close();
        }
        catch (Exception error) when (error is ArgumentException or InvalidDataException or InvalidOperationException or
            HttpRequestException or IOException or OperationCanceledException)
        { Status.Text = UiText.DescribeFailure(error); }
        finally { _saving = false; if (IsVisible) RefreshState(); }
    }

    private void CloseWindow(object sender, RoutedEventArgs args) => Close();
}
