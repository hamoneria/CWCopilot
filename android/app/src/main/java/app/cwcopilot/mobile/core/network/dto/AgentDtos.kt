package app.cwcopilot.mobile.core.network.dto

import kotlinx.serialization.Serializable

@Serializable
data class AgentHealthDto(
    val protocolVersion: String,
    val serviceVersion: String,
    val status: String,
    val startedAtUtc: String,
    val timestampUtc: String,
    val accessRole: String = "Robot",
    val capabilities: List<String>? = null,
)

@Serializable
data class AgentStatusDto(
    val protocolVersion: String,
    val revision: Long,
    val timestampUtc: String,
    val runMode: String,
    val activity: String,
    val radio: AgentRadioStatusDto,
    val audio: AgentAudioStatusDto,
    val operatorLease: OperatorLeaseSummaryDto? = null,
)

@Serializable
data class AgentRadioStatusDto(
    val model: String? = null,
    val connectionState: String,
    val frequencyHz: Long? = null,
    val mode: String? = null,
    val isTransmitting: Boolean,
    val transmitInterlockEnabled: Boolean,
    val lastError: String? = null,
)

@Serializable
data class AgentAudioStatusDto(
    val connectionState: String,
    val inputDisplayName: String? = null,
    val isMonitoring: Boolean,
    val lastError: String? = null,
    val signalRmsDbfs: Double? = null,
    val signalPeakDbfs: Double? = null,
)

@Serializable
data class OperatorLeaseSummaryDto(
    val clientName: String,
    val expiresAtUtc: String,
)

@Serializable
data class AgentEventDto(
    val sequence: Long,
    val timestampUtc: String,
    val type: String,
    val message: String,
    val statusRevision: Long,
    val decodedCw: AgentDecodedCwMessageDto? = null,
    val audioVisualization: AgentAudioVisualizationFrameDto? = null,
    val code: String? = null,
    val loggedQso: AgentLogbookEntryDto? = null,
    val cwReception: CwReceptionDto? = null,
    val uncertainCw: AgentDecodedCwMessageDto? = null,
)

@Serializable
data class AgentDecodedCwMessageDto(
    val text: String,
    val toneFrequencyHz: Double,
    val wordsPerMinute: Double,
    val envelopeContrastDb: Double,
    val radioFrequencyHz: Long? = null,
    val confidence: Double = 1.0,
)

@Serializable
data class AgentAudioVisualizationFrameDto(
    val rmsDbfs: Double,
    val peakDbfs: Double,
    val minimumFrequencyHz: Double,
    val maximumFrequencyHz: Double,
    val spectrumDbfs: List<Double>,
)

@Serializable
data class AgentSettingsDto(
    val operator: AgentOperatorProfileDto? = null,
    val hardware: AgentHardwareSettingsDto,
    val stationProfileId: String = "default",
    val stationProfileName: String = "Main station",
    val radioModelId: String = "icom-ic7100",
    val serverId: String? = null,
    val isTraining: Boolean = false,
)

@Serializable
data class AgentOperatorProfileDto(
    val callsign: String,
    val name: String? = null,
    val qth: String? = null,
    val locator: String? = null,
    val country: String? = null,
    val city: String? = null,
)

@Serializable
data class AgentHardwareSettingsDto(
    val radioModel: String? = null,
    val portName: String? = null,
    val baudRate: Int,
    val audioInputDisplayName: String? = null,
    val hasSavedAudioInput: Boolean,
    val allowedTransmitBands: List<String>? = null,
    val transmitBandPowerLimits: List<AgentTransmitBandPowerLimitDto>? = null,
    val supportsHumanizedCwTiming: Boolean = false,
)

@Serializable
data class AgentTransmitBandPowerLimitDto(
    val bandName: String,
    val maximumRfPowerLevel: Int,
)

@Serializable
data class AgentStationProfileSummaryDto(
    val id: String,
    val name: String,
    val radioModelId: String,
    val radioModelName: String,
    val isActive: Boolean,
    val callsign: String? = null,
    val hardwareConfigured: Boolean,
)

@Serializable
data class AgentStationProfilesDto(
    val activeProfileId: String,
    val profiles: List<AgentStationProfileSummaryDto>,
)

@Serializable
data class AgentHardwareDiscoveryDto(
    val serialPorts: List<String>,
    val audioInputs: List<AgentAudioInputOptionDto>,
    val savedPortName: String? = null,
    val savedBaudRate: Int,
    val savedAudioInputId: String? = null,
)

@Serializable
data class AgentAudioInputOptionDto(
    val id: String,
    val displayName: String,
    val isDefault: Boolean,
)

@Serializable
data class AgentLogbookDto(
    val totalCount: Int,
    val entries: List<AgentLogbookEntryDto>,
)

@Serializable
data class AgentLogbookEntryDto(
    val startedAtUtc: String,
    val callsign: String,
    val frequencyMegahertz: Double? = null,
    val mode: String? = null,
    val rstSent: String? = null,
    val rstReceived: String? = null,
)

@Serializable
data class AgentDiagnosticsDto(
    val files: List<AgentDiagnosticFileDto>,
)

@Serializable
data class AgentDiagnosticFileDto(
    val name: String,
    val length: Long,
    val lastWriteTimeUtc: String,
)

@Serializable
data class OperatorLeaseResponseDto(
    val leaseToken: String,
    val clientName: String,
    val expiresAtUtc: String,
)

@Serializable
data class OperatorHandoffSummaryDto(
    val requestId: String,
    val requesterClientName: String,
    val requestedAtUtc: String,
    val expiresAtUtc: String,
    val state: String,
)

@Serializable
data class OperatorHandoffTicketDto(
    val claimToken: String,
    val handoff: OperatorHandoffSummaryDto,
)

@Serializable
data class OperatorHandoffClaimResponseDto(
    val state: String,
    val lease: OperatorLeaseResponseDto? = null,
)

@Serializable
data class QsoRobotArmStatusDto(
    val capabilityEnabled: Boolean,
    val isArmed: Boolean,
    val expiresAtUtc: String? = null,
    val frequencyHz: Long? = null,
    val rfPowerLevel: Int? = null,
    val wordsPerMinute: Int? = null,
    val remainingMessages: Int,
)

@Serializable
data class SendCwResponseDto(
    val accepted: Boolean,
    val characterCount: Int,
    val wordsPerMinute: Int,
    val radioStateRestored: Boolean,
    val completedAtUtc: String,
    val receptionReady: Boolean? = null,
)

@Serializable
data class StopResponseDto(
    val accepted: Boolean,
    val statusRevision: Long,
    val timestampUtc: String,
)

@Serializable
data class AgentErrorDto(
    val code: String? = null,
    val error: String? = null,
    val message: String? = null,
    val currentLease: OperatorLeaseSummaryDto? = null,
)

@Serializable
data class AcquireOperatorLeaseRequestDto(
    val clientName: String,
    val requestedDurationSeconds: Int = 30,
)

@Serializable
data class RenewOperatorLeaseRequestDto(
    val requestedDurationSeconds: Int = 30,
)

@Serializable
data class RequestOperatorHandoffRequestDto(
    val clientName: String,
    val requestedDurationSeconds: Int = 120,
)

@Serializable
data class ResolveOperatorHandoffRequestDto(
    val requestId: String,
)

@Serializable
data class ConfigureReceiveRequestDto(
    val frequencyHz: Long,
    val mode: String,
    val filter: Int = 1,
    val squelchLevel: Int = 0,
)

@Serializable
data class SendCwRequestDto(
    val text: String,
    val wordsPerMinute: Int,
    val frequencyHz: Long,
    val rfPowerLevel: Int,
    val confirmation: String,
    val humanizedTiming: Boolean = false,
    val timingSeed: Int = 0,
    val stationOwnsQsoLogging: Boolean = true,
)

@Serializable
data class QsoRobotArmRequestDto(
    val confirmation: String,
    val frequencyHz: Long,
    val rfPowerLevel: Int,
    val wordsPerMinute: Int,
    val durationSeconds: Int,
    val maximumMessages: Int,
)

@Serializable
data class AppendQsoLogRequestDto(
    val startedAtUtc: String,
    val callsign: String,
    val frequencyHz: Long,
    val rstSent: String? = null,
    val rstReceived: String? = null,
)

@Serializable
data class UpdateOperatorProfileRequestDto(
    val callsign: String,
    val name: String? = null,
    val qth: String? = null,
    val locator: String? = null,
    val country: String? = null,
    val city: String? = null,
)

@Serializable
data class UpdateHardwareProfileRequestDto(
    val portName: String,
    val baudRate: Int,
    val audioInputId: String,
)

@Serializable
data class UpdateTransmitBandsRequestDto(
    val bandNames: List<String>,
    val powerLimits: List<AgentTransmitBandPowerLimitDto>? = null,
)

@Serializable
data class CreateAgentStationProfileRequestDto(
    val name: String,
    val radioModelId: String = "icom-ic7100",
)

@Serializable
data class UpdateAgentStationProfileRequestDto(
    val name: String,
    val radioModelId: String,
)

@Serializable
data class AgentStationProfileDefinitionDto(
    val id: String,
    val name: String,
    val radioModelId: String,
)

@Serializable
data class ApplyAgentStationProfilesRequestDto(
    val activeProfileId: String,
    val profiles: List<AgentStationProfileDefinitionDto>,
)
