using System.Collections;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Resources;
using System.Text.Json;
using CWCopilot.Agent.Client;
using CWCopilot.Contracts;

namespace CWCopilot.Desktop.Localization;

internal static partial class UiText
{
    // Сообщения из протокола не должны задавать язык панели оператора.
    // Сначала используем код, затем совместимость со старыми версиями станции.
    public static string DescribeFailure(Exception error, string fallbackKey = "ErrorDesktop")
    {
        if (error is HttpRequestException http)
        {
            if (http.StatusCode is HttpStatusCode.Unauthorized) return Get("ClientAccessHelp");
            if (http.StatusCode is HttpStatusCode.Forbidden) return Get("ErrorReadOnly");
            if (http.StatusCode is null) return Get("ClientOfflineHelp");
            string? code = AgentApiClient.GetErrorCode(http);
            if ((FailureByCode(code) ?? DecisionByCode(code)) is { } known) return known;
            if (KnownFailure(http.Message) is { } specific) return specific;
            if (code == "session_action_rejected") return Get("ErrorSessionAction");
            return http.StatusCode switch
            {
                HttpStatusCode.Conflict => Get("ErrorConflict"),
                HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => Get("ErrorTimeout"),
                _ => Format("ErrorService", (int)http.StatusCode.Value)
            };
        }

        string message = error.Message.Split('\n', 2)[0].TrimEnd();
        if (KnownFailure(message) is { } local) return local;
        if (IsLocalizedMessage(message)) return message;
        return Get(error switch
        {
            TimeoutException or OperationCanceledException => "ErrorTimeout",
            UnauthorizedAccessException or IOException => "ErrorFiles",
            JsonException or InvalidDataException or ArgumentException or FormatException => "ErrorInput",
            _ => fallbackKey
        });
    }

    private static bool IsLocalizedMessage(string message)
    {
        if (message.Length is 0 or > 2048) return false;
        ResourceSet? catalog = Resources.GetResourceSet(EffectiveCulture, true, true);
        if (catalog is null) return false;
        foreach (DictionaryEntry item in catalog)
        {
            if (item.Value is not string template) continue;
            if (template == message) return true;
            int first = template.IndexOf('{');
            if (first < 4 || !message.StartsWith(template[..first], StringComparison.Ordinal)) continue;
            string suffix = template[(template.LastIndexOf('}') + 1)..];
            if (message.EndsWith(suffix, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    public static string DescribeDeviceError(string message, string fallbackKey) =>
        KnownFailure(message) ?? Get(fallbackKey);

    internal static string? FailureByCode(string? code) => code switch
    {
        "receive.operator_busy" or "operator_lease_unavailable" => Get("ReceiveOtherOwner"),
        AgentProtocol.ReceiveNotReadyErrorCode => Get("CwReceivePreparationFailed"),
        "ai_settings_invalid" => Get("ErrorAiInvalid"),
        "ai_settings_conflict" => Get("ErrorAiChanged"),
        "session_contact_stale" => Get("ErrorContactStale"),
        "session_contact_changed" => Get("ErrorContactChanged"),
        "session_manual_call" => Get("ErrorManualCall"),
        "session_edited_reply" => Get("ErrorEditedReply"),
        "session_tx_busy" => Get("ErrorRobotTxBusy"),
        "session_operator_required" => Get("OperatorCallsignRequired"),
        "session_automation_disabled" => Get("AutomaticTXIsDisabledOnAgent"),
        "session_audio_output_required" => Get("UsbCwSetup"),
        "session_call_excluded" => Get("DecisionCorrespondentExcluded"),
        "session_revision_conflict" => Get("ErrorConflict"),
        "logbook.changed" => Get("EventLogbookChanged"),
        "radio_not_safe_for_takeover" or "safe_rx_unconfirmed" => Get("WorkspaceRadioFaultDetail"),
        AgentEventCodes.AudioNotConfigured => Get("AudioIsNotConfigured"),
        AgentEventCodes.RadioNotConfigured => Get("CATIsNotConfigured"),
        AgentEventCodes.AudioFaulted or AgentEventCodes.AudioDisconnected => Get("AudioInputFailed"),
        AgentEventCodes.RadioFaulted => Get("AlertCat"),
        AgentEventCodes.RadioDisconnected => Get("EventRadioDisconnected"),
        "audio.reconnect_failed" => Get("AudioReconnectFailed"),
        "audio.reconnected" => Get("AudioReconnected"),
        "radio.stopped" => Get("EventRadioDisconnected"),
        "audio.stopped" => Get("EventAudioStopped"),
        "cw.message_too_long" => Get("EventMessageTooLong"),
        "cw.low_confidence" => Get("LiveUncertainReception"),
        "cw.discontinuity" => Get("EventSignalBreak"),
        "transmission_interrupted" or "transmission_unconfirmed" => Get("ServerTxNotConfirmed"),
        "ai_request_limit_reached" => Get("AiRequestLimitReached"),
        "session_file_invalid" or "session_save_failed" or "session_event_overflow" => Get("ServerSessionRecoveryNotice"),
        "station_settings_unavailable" => Get("ServerSessionStationSettingsInvalid"),
        _ => null
    };

    private static string? KnownFailure(string message)
    {
        if (FailureByCode(message) is { } coded) return coded;
        if (message.Contains("safe RX", StringComparison.OrdinalIgnoreCase) &&
            (message.Contains("not confirmed", StringComparison.OrdinalIgnoreCase) ||
             message.Contains("has not confirmed", StringComparison.OrdinalIgnoreCase)) ||
            message.Contains("safe STOP was not confirmed", StringComparison.OrdinalIgnoreCase))
            return Get("WorkspaceRadioFaultDetail");
        if (message.Contains("Audio shutdown was not confirmed", StringComparison.OrdinalIgnoreCase))
            return Get("AudioStopUnconfirmedHelp");
        if (message.StartsWith("The station operator currently has control", StringComparison.Ordinal))
            return Get("ReceiveOtherOwner");
        foreach (string model in RadioModelLabels)
        {
            if (message == $"{model} did not respond before the timeout.") return Format("RadioResponseTimeout", model);
            if (message == $"The {model} COM port is unavailable or in use by another program.") return Format("RadioPortBusy", model);
            if (message == $"The {model} COM port could not be opened.") return Format("RadioPortOpen", model);
            if (message == $"Communication with the {model} COM port failed.") return Format("RadioPortFailed", model);
            if (message == $"The {model} hardware session could not be established.") return Format("RadioOpenFailed", model);
        }
        return message switch
        {
            "The saved USB audio input is unavailable. Check the USB connection." => Get("SavedAudioInputUnavailable"),
            "Select the station audio input in settings." => Get("AudioIsNotConfigured"),
            "The local hardware profile is not configured." => Get("CATIsNotConfigured"),
            "Connect the radio to the Agent first." or "Connect the IC-7100 to the Agent first." => Get("RadioIsNotConnected"),
            "The original radio state could not be restored." => Get("AgentDidNotConfirmFullRadioRestorationAfterTransmission"),
            "The transmission was cancelled by STOP. Submit a new command to continue." => Get("TransmissionCancelledByTheOperator"),
            "Transmission is only allowed inside a reference CW segment of the selected band." => Get("TransmissionIsAllowedOnlyInsideTheSelectedBandSListedCWSegment"),
            "The USB audio input is in use by another program." => Get("AudioDeviceBusy"),
            "The USB audio input format is not supported." => Get("AudioFormatUnsupported"),
            "Continuous CW audio monitoring could not start." or "The audio monitor did not start." => Get("AudioInputFailed"),
            "The radio did not connect." => Get("RadioIsNotConnected"),
            "The receiver was not configured." => Get("ReceiveNotConfirmed"),
            "Configure the local operator profile first." => Get("OperatorCallsignRequired"),
            "Agent authentication failed." => Get("ClientAccessHelp"),
            "Agent credential does not allow this operation." => Get("ErrorReadOnly"),
            "Robot CW transmission stopped before completion; radio restoration was requested." or
                "CW transmission stopped before completion; radio restoration was requested." => Get("ServerTxNotConfirmed"),
            _ => null
        };
    }

    private static readonly string[] RadioModelLabels = ["IC-7100", "X6100"];
}
