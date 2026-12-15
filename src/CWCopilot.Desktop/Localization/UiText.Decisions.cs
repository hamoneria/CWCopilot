namespace CWCopilot.Desktop.Localization;

internal static partial class UiText
{
    // В журнале и в текущем состоянии автомат использует одни и те же коды.
    public static string DescribeDecision(string code) =>
        DecisionByCode(code) ?? Get("DecisionUnknown");

    internal static string? DecisionByCode(string? code) => code switch
    {
        "schedule_no_window" or "schedule_finished" => Get("DecisionScheduleNoWindow"),
        "schedule_waiting" => Get("DecisionScheduleWaiting"),
        "schedule_window_open" => Get("DecisionScheduleWindowOpen"),
        "schedule_window_closed" => Get("DecisionScheduleWindowClosed"),
        "schedule_tx_deferred" => Get("DecisionScheduleTxDeferred"),
        "outside_time_window" => Get("DecisionOutsideTimeWindow"),
        "correspondent_excluded" => Get("DecisionCorrespondentExcluded"),
        "repeat_qso_skipped" or "worked_before_skipped" => Get("DecisionRepeatQsoSkipped"),
        "correspondent_selected" => Get("DecisionCorrespondentSelected"),
        "tx_confirmed" => Get("DecisionTxConfirmed"),
        "ai_tx_confirmed" => Get("DecisionAiTxConfirmed"),
        "tx_rejected" => Get("DecisionTxRejected"),
        "ai_decision" => Get("DecisionAiDecision"),
        "stop_requested" or "stopped" => Get("DecisionStopRequested"),
        "mode_handoff" => Get("DecisionModeHandoff"),
        "operator_lock" or "agent_capability_lock" => Get("DecisionOperatorLock"),
        "operator_profile_missing" => Get("DecisionOperatorProfileMissing"),
        "radio_not_ready" => Get("DecisionRadioNotReady"),
        "receive_pipeline_unhealthy" or "audio_resume_failed" => Get("DecisionReceivePipelineUnhealthy"),
        "frequency_outside_cw_segment" => Get("DecisionFrequencyOutsideCwSegment"),
        "rf_power_limit" => Get("DecisionRfPowerLimit"),
        "message_length_limit" or "body_too_long" or "message_too_long" => Get("DecisionMessageLengthLimit"),
        "message_duration_limit" or "duration_too_long" => Get("DecisionMessageDurationLimit"),
        "attempt_limit" or "transmission_limit_reached" => Get("DecisionAttemptLimit"),
        "message_limit_reached" => Get("DecisionMessageLimitReached"),
        "session_timeout" => Get("DecisionSessionTimeout"),
        "empty_reply" => Get("DecisionEmptyReply"),
        "ai_request_started" => Get("DecisionAiRequestStarted"),
        "ai_request_retry" => Get("DecisionAiRequestRetry"),
        "ai_request_limit_reached" => Get("DecisionAiRequestLimitReached"),
        "authentication_failed" => Get("DecisionAuthenticationFailed"),
        "endpoint_not_found" => Get("DecisionEndpointNotFound"),
        "rate_limited" => Get("DecisionRateLimited"),
        "provider_timeout" or "request_timeout" => Get("DecisionProviderTimeout"),
        "network_failure" or "provider_unavailable" => Get("DecisionNetworkFailure"),
        "provider_rejected_request" or "provider_failure" or "invalid_response" => Get("DecisionProviderRejectedRequest"),
        "response_too_large" or "request_too_large" => Get("DecisionResponseTooLarge"),
        "redirect_blocked" or "request_uri_unsafe" => Get("DecisionRedirectBlocked"),
        "not_addressed_to_session" => Get("DecisionNotAddressedToSession"),
        "unsupported_character" or "message_not_cw_safe" => Get("DecisionUnsupportedCharacter"),
        "callsign_in_body" => Get("DecisionCallsignInBody"),
        "radio_restore_not_confirmed" or "safe_rx_unconfirmed" => Get("DecisionRadioRestoreNotConfirmed"),
        "qso_completed" => Get("DecisionQsoCompleted"),
        "formal_qso_completed" => Get("DecisionFormalQsoCompleted"),
        "soft_stop_completed" => Get("DecisionSoftStopCompleted"),
        "transmission_cancelled" => Get("DecisionTransmissionCancelled"),
        "stale_contact" or "stale_reply" or "invalid_pending_reply" => Get("DecisionStaleContact"),
        "reservation_lost" => Get("DecisionReservationLost"),
        "event_stream_ended" or "agent_error" or "automation_failed" => Get("DecisionEventStreamEnded"),
        "ai_server_not_configured" => Get("DecisionAiServerNotConfigured"),
        "ai_privacy_permission_required" => Get("DecisionAiPrivacyPermissionRequired"),
        "operator_profile_changed" => Get("DecisionOperatorProfileChanged"),
        _ => null
    };
}
