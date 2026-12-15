package app.cwcopilot.mobile.core.network.dto

import kotlinx.serialization.Serializable

@Serializable
data class StationSessionDto(
    val stationProfileId: String,
    val revision: Long,
    val mode: String,
    val runState: String,
    val phase: String,
    val stage: String,
    val remoteCallsign: String? = null,
    val draftText: String = "",
    val receivedRst: String? = null,
    val sentRst: String? = null,
    val qsoStartedAtUtc: String? = null,
    val deadlineUtc: String? = null,
    val logged: Boolean = false,
    val history: List<StationExchangeDto> = emptyList(),
    val expectations: List<StationExpectationDto> = emptyList(),
    val errorCode: String? = null,
    val serverTimeUtc: String? = null,
    val automation: StationAutomationDto? = null,
    val stageStartedAtUtc: String? = null,
    val cqCallsSent: Int = 0,
    val cqCycleNumber: Int = 1,
    val stageDetail: String? = null,
    val transmitStartedAtUtc: String? = null,
    val transmitText: String? = null,
    val decisions: List<StationDecisionDto>? = null,
    val aiRequestsUsed: Int = 0,
    val aiRequestsRemaining: Int? = null,
    val aiConversationStyle: String? = null,
)

@Serializable
data class StationExchangeDto(val sequence: Long, val timestampUtc: String, val isReceived: Boolean,
    val text: String, val confirmed: Boolean, val frequencyHz: Long)

@Serializable
data class StationExpectationDto(val isReceived: Boolean, val text: String)

@Serializable
data class StationDecisionDto(val sequence: Long, val timestampUtc: String, val code: String,
    val explanation: String, val callsign: String? = null)

@Serializable
data class StationAutomationDto(
    val frequencyHz: Long,
    val rfPowerLevel: Int = 13,
    val wordsPerMinute: Int = 20,
    val sessionDurationSeconds: Int = 3600,
    val initiateCq: Boolean = false,
    val maximumCqCalls: Int = 3,
    val listenBeforeTransmitSeconds: Int = 60,
    val replyWaitSeconds: Int = 25,
    val listenBetweenCqCyclesSeconds: Int = 300,
    val maximumTotalTransmissions: Int = 60,
    val continueAfterCompletedQso: Boolean = true,
    val humanizedTiming: Boolean = false,
    val timingSeed: Int = 0,
    val workedBeforeWindowHours: Int = 24,
    val exchangeTimeoutSeconds: Int = 40,
    val closingTimeoutSeconds: Int = 30,
    val maximumPhaseRetries: Int = 2,
    val cooldownSeconds: Int = 15,
    val maximumAiMessages: Int = 3,
    val maximumAiHistoryTurns: Int = 6,
    val remoteCallsign: String? = null,
    val schedule: StationScheduleDto? = null,
    val correspondents: StationCorrespondentsDto? = null,
)

@Serializable
data class StationScheduleDto(val timeZoneId: String, val windows: List<StationWindowDto>)

@Serializable
data class StationWindowDto(val days: Int, val startMinute: Int, val endMinute: Int)

@Serializable
data class StationCorrespondentsDto(val priorityCallsigns: List<String>, val excludedCallsigns: List<String>,
    val repeatScope: String = "SameBand")

@Serializable
data class UpdateSessionDto(val expectedRevision: Long, val mode: String, val draftText: String? = null,
    val prepareCq: Boolean = false, val resetQso: Boolean = false, val selectedReceiveSequence: Long? = null,
    val automation: StationAutomationDto? = null)

@Serializable
data class StartSessionDto(val expectedRevision: Long, val mode: String, val settings: StationAutomationDto,
    val confirmAutomaticTransmit: Boolean)

@Serializable
data class PauseSessionDto(val afterCurrentQso: Boolean = false)

@Serializable
data class RecoverSessionDto(val expectedRevision: Long)

@Serializable
data class CwReceptionDto(val signals: List<CwReceptionSignalDto>, val selectedToneFrequencyHz: Double? = null,
    val automaticToneTracking: Boolean = true)

@Serializable
data class CwReceptionSignalDto(val toneFrequencyHz: Double, val text: String, val morse: String,
    val confidence: Double, val isKeyDown: Boolean, val isSelected: Boolean, val wordsPerMinute: Double,
    val envelope: List<Float>? = null, val envelopeSampleDurationMilliseconds: Int = 10)
