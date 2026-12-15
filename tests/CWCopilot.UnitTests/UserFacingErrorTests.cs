using System.Net;
using CWCopilot.Contracts;
using CWCopilot.Desktop.Localization;

namespace CWCopilot.UnitTests;

[Collection(DesktopLocalizationTestGroup.Name)]
public sealed class UserFacingErrorTests
{
    [Theory]
    [InlineData("ru", "Управление", "не ответил", "занят")]
    [InlineData("en", "Control", "timed out", "using")]
    [InlineData("de", "Steuerung", "antwortet nicht", "verwendet")]
    public void ServerMessagesUseTheSelectedLanguage(string language, string busy, string timeout, string audio)
    {
        try
        {
            UiText.ApplyLanguage(language);
            HttpRequestException conflict = new("The station operator currently has control. Observe the active receive state or try again after control is released.", null, HttpStatusCode.Conflict);
            Assert.Contains(busy, UiText.DescribeFailure(conflict), StringComparison.Ordinal);
            Assert.Contains(timeout, UiText.DescribeDeviceError("IC-7100 did not respond before the timeout.", "AlertCat"), StringComparison.Ordinal);
            Assert.Contains(audio, UiText.DescribeDeviceError("The USB audio input is in use by another program.", "AudioInputFailed"), StringComparison.Ordinal);
            const string unknown = "UNTRANSLATED TEST DETAILS";
            AgentEvent warning = new(1, DateTimeOffset.UnixEpoch, AgentEventType.Warning, unknown, 2);
            Assert.Equal(UiText.Get("EventWarning"), UiText.DescribeAgentEvent(warning));
            Assert.Equal(UiText.Get("LiveUncertainReception"), UiText.DescribeAgentEvent(warning with { Code = "cw.low_confidence" }));
            Assert.Equal(UiText.Get("AlertCat"), UiText.DescribeAgentEvent(warning with { Code = AgentEventCodes.RadioFaulted }));
            Assert.DoesNotContain(unknown, UiText.DescribeFailure(new InvalidOperationException(unknown)), StringComparison.Ordinal);
            Assert.Equal(UiText.Get("WorkspaceRadioFaultDetail"), UiText.DescribeDeviceError("Safe RX was not confirmed.", "AlertCat"));
            Assert.Equal(UiText.Get("EventReceptionUpdated"), UiText.DescribeAgentEvent(warning with { Type = AgentEventType.CwReceptionUpdated }));
            Assert.Equal(UiText.Get("DecisionScheduleWaiting"), UiText.DescribeDecision("schedule_waiting"));
            Assert.Equal(UiText.Get("DecisionUnknown"), UiText.DescribeDecision(unknown));
            Assert.Equal(UiText.Get("DecisionProviderTimeout"), UiText.DescribeDecision("request_timeout"));
            Assert.Equal(UiText.Get("DecisionProviderTimeout"), UiText.DescribeDecision("provider_timeout"));
            Assert.Equal(UiText.Get("ErrorContactStale"), UiText.FailureByCode("session_contact_stale"));
            Assert.Equal(UiText.Get("ErrorContactChanged"), UiText.FailureByCode("session_contact_changed"));
            Assert.Equal(UiText.Get("ErrorManualCall"), UiText.FailureByCode("session_manual_call"));
            Assert.Equal(UiText.Get("ErrorAiChanged"), UiText.FailureByCode("ai_settings_conflict"));
            Assert.Equal(UiText.Get("ReceiveOtherOwner"), UiText.FailureByCode("receive.operator_busy"));
            Assert.Equal(UiText.Get("CwReceivePreparationFailed"), UiText.FailureByCode(AgentProtocol.ReceiveNotReadyErrorCode));
            Assert.Equal(UiText.Get("OwnerAutomation"), UiText.DescribeClientName("Автомат станции"));
            Assert.Equal(UiText.Get("OwnerBrowser"), UiText.DescribeClientName("CWCopilot Browser"));
            Assert.Equal(UiText.Get("OwnerRemote") + " · ABC123", UiText.DescribeClientName("Remote client · ABC123"));
            Assert.Equal(UiText.Get("OwnerAtStation") + " · ABC123", UiText.DescribeClientName("Stationsfenster · ABC123"));
            Assert.Equal("Synthetic Owner · ABC123", UiText.DescribeClientName("Synthetic Owner · ABC123"));
            Assert.Equal("Remote client · custom", UiText.DescribeClientName("Remote client · custom"));
            string detail = UiText.Format("ReceiveOwned", "TEST");
            Assert.Equal(detail, UiText.DescribeFailure(new InvalidOperationException(detail)));
        }
        finally
        {
            UiText.ApplyLanguage("system");
            UiText.UseCurrentCultureForTests();
        }
    }
}
