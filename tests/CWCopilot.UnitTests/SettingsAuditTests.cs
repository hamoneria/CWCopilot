using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;
using CWCopilot.Desktop;
using CWCopilot.Desktop.Localization;
using CWCopilot.Desktop.ViewModels;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class SettingsAuditTests
{
    [Fact]
    public void HardwareShortcutTargetsEquipmentAndObserverCannotEditIt()
    {
        Exception? failure = null;
        Thread thread = new(() =>
        {
            SettingsWindow? window = null;
            try
            {
                window = new SettingsWindow(DispatchProxy.Create<IAgentApiClient, RejectAllCalls>(),
                    focusHardware: true, readOnlyStation: true);
                Assert.False(Assert.IsType<SettingsWindowViewModel>(window.DataContext).CanEditStation);
                window.Show();
                window.Measure(new Size(650, 650));
                window.Arrange(new Rect(0, 0, 650, 650));
                window.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Border card = Assert.IsType<Border>(window.FindName("HardwareSettingsCard"));
                StackPanel contents = Assert.IsType<StackPanel>(card.Child);
                Assert.Equal(UiText.Get("AgentEquipment"), Assert.IsType<TextBlock>(contents.Children[0]).Text);
                Assert.False(card.IsEnabled);
            }
            catch (Exception exception) { failure = exception; }
            finally { window?.Close(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }
    [Fact]
    public async Task ObserverSavingSettingsNeverAcquiresControlOrChangesStation()
    {
        IAgentApiClient api = DispatchProxy.Create<IAgentApiClient, RejectAllCalls>();
        using SettingsWindowViewModel model = new(api, readOnlyStation: true);
        model.Callsign = "XX0TEST";
        await model.SaveAsync();
        Assert.True(model.LastOperationSucceeded);
        Assert.False(model.CanEditStation);
    }

    [Fact]
    public void UnavailableSavedHardwareRemainsSelectedAndDoesNotBecomeAnUnsavedReplacement()
    {
        using SettingsWindowViewModel model = new(DispatchProxy.Create<IAgentApiClient, RejectAllCalls>());
        AgentHardwareDiscoveryResponse discovery = new(["COM998"],
            [new AgentAudioInputOption("synthetic-other", "Other test input", true)],
            "COM999", 19200, "synthetic-missing");
        typeof(SettingsWindowViewModel).GetMethod("ApplyHardwareDiscovery", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(model, [discovery]);
        Assert.Equal("COM999", model.SelectedHardwarePort);
        Assert.Contains("COM999", model.HardwareSerialPorts);
        Assert.Equal("synthetic-missing", model.SelectedHardwareAudioInputId);
        Assert.Contains(model.HardwareAudioInputs, item => item.Id == "synthetic-missing");
        Assert.Equal(UiText.Get("HardwareSelectionUnavailable"), model.HardwareSelectionStatus);
        model.SelectedHardwareAudioInputId = "synthetic-other";
        Assert.Equal(UiText.Get("HardwareSelectionPending"), model.HardwareSelectionStatus);
    }

    public class RejectAllCalls : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException("Unexpected station call: " + targetMethod?.Name);
    }
}
